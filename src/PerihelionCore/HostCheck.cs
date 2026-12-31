using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Client.UI.InGame;
using Keen.Game2.Client.UI.Shared.SystemNotification;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Services.GameSessions;
using Keen.VRage.Library.Utils;
using Steamworks;

namespace Perihelion
{
    /// <summary>
    /// The host's loader leaves its mod versions in its Steam status, together with the ids of the
    /// players in the world. The loader of each of those players reads it, shows a toast when a mod
    /// differs, and offers to copy the host's mods. Works between Steam friends only.
    ///
    /// Before joining, the same is read from friends who are hosting (see JoinGate).
    /// Hosting with Perihelion is the host's yes to handing out the mods it runs; there is a switch to stop
    /// that. The player always has to confirm the list, with a warning. The files travel over Steam,
    /// apart from the game's own traffic.
    /// </summary>
    internal static class HostCheck
    {
        private const string PlayersKey = "perihelion_for", ModsKey = "perihelion_", ShareKey = "perihelion_share", MeKey = "perihelion_me";
        private const int Channel = 7342, Reliable = 8 | 32;     // 32: start over when an earlier connection broke
        private static readonly FieldInfo Clients = typeof(IdentitiesSessionComponent).GetField("_clientIds", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly Dictionary<string, string> Published = new();
        private static Mods _mods;
        private static DispatcherTimer _timer, _wire;
        private static string _told = "";
        private static int _errors;

        // ---- what the settings page shows ---------------------------------------------------
        public static string HostName = "";                 // empty: not in someone else's game, or no loader there
        public static bool HostShares;
        public static List<(string Name, string Text)> Plan = new();
        public static string Progress = "";                 // while copying
        public static bool Copying => _receiver != null;
        private static Offer _offer;
        private static string _myId = "", _shown = "";

        /// <summary>A hosting friend whose mods differ. Sure: the join is known to go to this friend.</summary>
        public sealed record Offer(CSteamID Id, string Name, bool Shares, List<(string Name, string Text)> Plan, bool Sure);

        /// <summary>Shown wherever mods can be copied, before the button that does it.</summary>
        public const string Warning = "Warning: mods are programs that run on your PC with full access to it. A synced mod could contain malicious code, and Perihelion can't check for that. Only sync with someone you trust. Your current files are kept in the Backup folder.";

        private static Offer Read(CSteamID friend, bool sure, out List<string> differ)
        {
            var note = Note.Read(Enumerable.Range(0, Note.MaxParts).Select(n => SteamFriends.GetFriendRichPresence(friend, ModsKey + n)));
            var mine = _mods.Shared();
            differ = Note.Differences(note, mine);
            return new Offer(friend, SteamFriends.GetFriendPersonaName(friend), SteamFriends.GetFriendRichPresence(friend, ShareKey) == "1", Note.Plan(note, mine, _mods.SwitchedOff), sure);
        }

        private static bool Hosts(CSteamID friend) => SteamFriends.GetFriendRichPresence(friend, PlayersKey) != "";

        /// <summary>What to ask before joining this session, or null to just join.</summary>
        public static Offer OfferFor(GameSessionID session)
        {
            Sessions(out var client, out _);
            if (client != null || _receiver != null || _mods.SafeMode) return null;      // in a world there is no menu to ask in; the toast tells
            var hosting = FriendsInGame().Where(Hosts).ToList();
            if (hosting.Count == 0) return null;

            CSteamID target = default;
            var lobby = session?.GetType().GetProperty("LobbyId")?.GetValue(session) as ulong?;
            if (lobby is ulong l) target = hosting.FirstOrDefault(f => SteamFriends.GetFriendGamePlayed(f, out var g) && g.m_steamIDLobby.m_SteamID == l);
            else if (session is GameSessionJoinCode code) target = hosting.FirstOrDefault(f => SteamFriends.GetFriendRichPresence(f, MeKey) == code.Host.ToString());
            bool sure = target != default;
            if (!sure)
            {
                if (hosting.Count != 1) return null;
                target = hosting[0];
            }
            var offer = Read(target, sure, out _);
            return offer.Plan.Count == 0 ? null : offer;
        }

        private static bool _share = true;
        public static bool Share
        {
            get => _share;
            set
            {
                _share = value;
                Mods.Settings["ShareWithFriends"] = value ? "on" : "off";
                Mods.Log("Sharing mods with Steam friends while hosting: " + (value ? "on" : "off"));
            }
        }

        public static void Start(Mods mods)
        {
            _mods = mods;
            _share = Mods.Settings["ShareWithFriends"] != "off";
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _timer.Tick += (_, _) =>
            {
                try { Check(); }
                catch (Exception e)
                {
                    Mods.Log("Comparing with the host: " + e.Message);
                    if (++_errors >= 5) { _timer.Stop(); Mods.Log("Comparing with the host is off until the game restarts."); }
                }
            };
            _timer.Start();
            // Finding a route takes Steam some seconds, so have it ready before anyone asks.
            try { SteamNetworkingUtils.InitRelayNetworkAccess(); } catch (Exception e) { Mods.Log("Steam network: " + e.Message); }
            _wire = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            _wire.Tick += (_, _) =>
            {
                try { Wire(); }
                catch (Exception e) { Mods.Log("Copying mods: " + e); End("Copying failed: " + e.Message); Outgoing.Clear(); }
            };
        }

        /// <summary>The next loader writes the status again if it still hosts.</summary>
        public static void Stop()
        {
            _timer?.Stop();
            _wire?.Stop();
            Outgoing.Clear();
            Clear();
        }

        private static void Check()
        {
            Sessions(out var client, out var server);
            var me = client == null ? null : Component<ClientPlayersSessionComponent>(client);
            if (me == null || server != null)
            {
                if (server != null) Publish(server); else { Clear(); Players.Clear(); }
                _told = "";
                Offer found = null;
                if (server == null && !_mods.SafeMode)
                    foreach (var friend in FriendsInGame())     // main menu: is a friend hosting?
                    {
                        SteamFriends.RequestFriendRichPresence(friend);
                        if (found == null && Hosts(friend) && Read(friend, false, out _) is { Plan.Count: > 0 } o) found = o;
                    }
                SetHost(found);
                if (server != null && _share) _wire.Start();
                else if (_receiver == null && Outgoing.Count == 0) _wire.Stop();
                return;
            }
            Clear();
            Players.Clear();
            if (_receiver == null) _wire.Stop();

            if (_mods.SafeMode) { SetHost(null); return; }      // nothing runs, so there is nothing to compare
            _myId = me.LocalPlayerIdentity.ToString();
            foreach (var friend in FriendsInGame())
            {
                SteamFriends.RequestFriendRichPresence(friend);
                if (!SteamFriends.GetFriendRichPresence(friend, PlayersKey).Split(',').Contains(_myId)) continue;

                SetHost(Read(friend, true, out var differ));
                var text = string.Join("\n", differ);
                if (text == _told) return;
                _told = text;
                if (differ.Count == 0) return;
                Mods.Log("Not the same as the host: " + string.Join("; ", differ));
                Component<InGameUI>(client)?.DisplayNotification(new NotificationViewModel("Your mods differ from the host's",
                    text + (HostShares ? "\nSettings, Mods Settings, Sync mods" : ""), TimeSpan.FromSeconds(12), null));
                return;
            }
            SetHost(null);
        }

        private static IEnumerable<CSteamID> FriendsInGame()
        {
            var app = SteamUtils.GetAppID();
            int friends = SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate);
            for (int i = 0; i < friends; i++)
            {
                var friend = SteamFriends.GetFriendByIndex(i, EFriendFlags.k_EFriendFlagImmediate);
                if (SteamFriends.GetFriendGamePlayed(friend, out var game) && game.m_gameID.AppID() == app) yield return friend;
            }
        }

        private static void SetHost(Offer offer)
        {
            if (_receiver != null) return;      // not while copying
            _offer = offer; HostName = offer?.Name ?? ""; HostShares = offer?.Shares == true; Plan = offer?.Plan ?? new();
            var now = offer == null ? "" : $"{offer.Id}|{offer.Shares}|{string.Join(";", offer.Plan)}";
            if (now == _shown) return;
            _shown = now;
            ModsScreen.Refresh(null);
        }

        // ---- host side ----------------------------------------------------------------------

        private static readonly HashSet<string> Players = new();        // ids of the players in my world
        private static readonly Dictionary<CSteamID, Queue<byte[]>> Outgoing = new();

        private static void Publish(Session server)
        {
            Players.Clear();
            var identities = Component<IdentitiesSessionComponent>(server);
            if (identities != null && Clients?.GetValue(identities) is IDictionary ids)
                foreach (var id in ids.Values) Players.Add(id.ToString());
            var who = "";
            foreach (var p in Players) if (who.Length + p.Length + 1 <= Note.MaxValue) who += (who == "" ? "" : ",") + p;
            Set(PlayersKey, who);
            Set(ShareKey, _share ? "1" : "");
            if (identities != null) Set(MeKey, identities.TryGetUserOf(identities.LocalIdentity)?.ToString() ?? "");
            var parts = Note.Write(_mods.Shared().Select(m => (m.Name, m.Version, m.Hash)));
            for (int n = 0; n < Note.MaxParts; n++) Set(ModsKey + n, n < parts.Count ? parts[n] : "");
            if (_share) foreach (var friend in FriendsInGame()) { var to = Identity(friend); SteamNetworkingMessages.AcceptSessionWithUser(ref to); }
        }

        private static void Serve(CSteamID from, byte[] message)
        {
            if (!Transfer.ReadRequest(message, out _, out var names)) return;
            if (!_share || !SteamFriends.HasFriend(from, EFriendFlags.k_EFriendFlagImmediate))
            {
                Mods.Log($"Refused to send mods to someone who isn't a Steam friend, or while sharing is off.");
                return;
            }
            if (Outgoing.ContainsKey(from)) return;     // already being served
            var queue = new Queue<byte[]>();
            foreach (var n in names.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var data = _mods.FileToShare(n);
                if (data == null) { queue.Clear(); queue.Enqueue(Transfer.Refusal($"The host can't send {n}. If its file was just changed, the host has to press Reload first.")); break; }
                foreach (var m in Transfer.FileMessages(n, data)) queue.Enqueue(m);
            }
            Mods.Log($"Sending {string.Join(", ", names)} to a friend.");
            Outgoing[from] = queue;
        }

        // ---- player side --------------------------------------------------------------------

        private static Transfer.Receiver _receiver;
        private static CSteamID _source;
        private static long _lastNews, _lastTry;
        private static byte[] _request;

        private static Action<string> _onProgress;
        private static Action<bool, string> _onEnd;

        /// <summary>The player has confirmed the list on the settings page.</summary>
        public static void Sync() { if (_offer != null) Sync(_offer, null, null); }

        /// <summary>The player has confirmed the list.</summary>
        public static void Sync(Offer from, Action<string> progress, Action<bool, string> end)
        {
            if (_receiver != null || !from.Shares || from.Plan.Count == 0) { end?.Invoke(false, "Copying is not possible right now."); return; }
            _onProgress = progress;
            _onEnd = end;
            var names = from.Plan.Select(p => p.Name).ToList();
            if (!_mods.Has("0Harmony")) names.Add("0Harmony");      // a library some mods need
            _source = from.Id;
            _receiver = new Transfer.Receiver(names);
            _lastNews = _lastTry = Environment.TickCount64;
            _request = Transfer.Request(_myId, names);
            Hang(_source);      // whatever is left of an earlier try
            Progress = "Asking the host…";
            Mods.Log($"Asking the host for {string.Join(", ", names)}.");
            var result = Send(_source, _request);
            if (result != EResult.k_EResultOK) { End("Steam could not reach the host: " + result); return; }
            _wire.Start();
            ModsScreen.Refresh(null);
        }

        private static void Take(byte[] message)
        {
            _lastNews = Environment.TickCount64;
            _receiver.Add(message);
            if (_receiver.Error != null) { End("Nothing was changed. " + _receiver.Error); return; }
            Progress = $"Copying… {_receiver.Bytes / 1024} KB";
            ModsScreen.ShowProgress(Progress);
            _onProgress?.Invoke(Progress);
            if (!_receiver.Done) return;
            var files = _receiver.Files;
            try
            {
                var versions = _mods.Shared().ToDictionary(m => m.Name, m => m.Version, StringComparer.OrdinalIgnoreCase);
                Transfer.Install(_mods.Folder, files, n => versions.GetValueOrDefault(n));
            }
            catch (Exception e) { Mods.Log("Installing: " + e); End("The mods could not be installed: " + e.Message); return; }
            Mods.Log($"Copied from the host: {string.Join(", ", files.Keys)}");
            var result = _mods.Reload();
            Mods.Log(result);
            Plan = new();
            End("Synced with the host. " + result, true);
        }

        private static void End(string message, bool ok = false)
        {
            if (_receiver == null) return;
            _receiver = null;
            if (!ok) Hang(_source);
            var end = _onEnd;
            _onEnd = null; _onProgress = null;
            Progress = "";
            Mods.Log(message);
            ModsScreen.Refresh(message);
            end?.Invoke(ok, message);
        }

        // ---- the wire -----------------------------------------------------------------------

        private static void Wire()
        {
            var pointers = new IntPtr[16];
            int count = SteamNetworkingMessages.ReceiveMessagesOnChannel(Channel, pointers, pointers.Length);
            for (int i = 0; i < count; i++)
            {
                byte[] data;
                CSteamID from;
                try
                {
                    var m = SteamNetworkingMessage_t.FromIntPtr(pointers[i]);
                    from = m.m_identityPeer.GetSteamID();
                    data = new byte[Math.Clamp(m.m_cbSize, 0, 512 * 1024)];
                    Marshal.Copy(m.m_pData, data, 0, data.Length);
                }
                finally { SteamNetworkingMessage_t.Release(pointers[i]); }
                if (_receiver != null) { if (from == _source) Take(data); }
                else if (_share) Serve(from, data);
            }

            foreach (var (to, queue) in Outgoing.ToList())
            {
                while (queue.Count > 0)
                {
                    var result = Send(to, queue.Peek());
                    if (result == EResult.k_EResultLimitExceeded) break;      // Steam's buffer is full, go on next time
                    if (result != EResult.k_EResultOK) { Mods.Log("Sending stopped: " + result); queue.Clear(); break; }
                    queue.Dequeue();
                }
                if (queue.Count == 0) Outgoing.Remove(to);
            }

            // The connection broke before anything came: ask again, on a new one.
            if (_receiver is { Bytes: 0 } && Environment.TickCount64 - _lastTry > 3000 && Broken(_source))
            {
                _lastTry = Environment.TickCount64;
                Mods.Log("The connection to the host failed. Trying again.");
                Hang(_source);
                Send(_source, _request);
            }
            if (_receiver != null && Environment.TickCount64 - _lastNews > 45000) End("The host did not answer. Nothing was changed.");
        }

        private static bool Broken(CSteamID user)
        {
            var id = Identity(user);
            return SteamNetworkingMessages.GetSessionConnectionInfo(ref id, out _, out _) is ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_None
                or ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer or ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally;
        }

        private static void Hang(CSteamID user)
        {
            var id = Identity(user);
            SteamNetworkingMessages.CloseSessionWithUser(ref id);
        }

        private static SteamNetworkingIdentity Identity(CSteamID user)
        {
            var id = new SteamNetworkingIdentity();
            id.SetSteamID(user);
            return id;
        }

        private static EResult Send(CSteamID to, byte[] data)
        {
            var id = Identity(to);
            var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try { return SteamNetworkingMessages.SendMessageToUser(ref id, pin.AddrOfPinnedObject(), (uint)data.Length, Reliable, Channel); }
            finally { pin.Free(); }
        }

        // ---- small helpers ------------------------------------------------------------------

        private static void Clear()
        {
            foreach (var key in Published.Keys.ToList()) Set(key, "");
        }

        private static void Set(string key, string value)
        {
            if (Published.GetValueOrDefault(key, "") == value) return;
            if (SteamFriends.SetRichPresence(key, value)) Published[key] = value;
        }

        private static void Sessions(out Session client, out Session server)
        {
            client = server = null;
            if (!VRageCore.HasValue || Singleton<VRageCore>.Instance.Engine?.Scene?.UserObject is not GameCoreScene core) return;
            foreach (var entity in core.Entities.ToArray())
                foreach (var c in entity.Components)
                {
                    if (c is not WorldSessionComponent { OwnedSession: { } session }) continue;
                    if (Component<InGameUI>(session) != null) client = session;
                    else if (Component<IdentitiesSessionComponent>(session) != null) server = session;
                }
        }

        private static T Component<T>(Session session) where T : class
        {
            var holder = session.SessionComponents;
            if (holder != null) foreach (var c in holder.Components) if (c is T t) return t;
            return null;
        }
    }
}
