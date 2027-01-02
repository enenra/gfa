using System;
using System.Collections.Generic;
using System.Text;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.ModAPI;
using VRage.Utils;
using VRageMath;

namespace enenra.GFA
{
    /// <summary>
    /// Shows a banner with the name of the MES zone a player is in.
    /// The server picks the smallest zone around each player and sends its name to them, the client draws the banner.
    /// </summary>
    [MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
    public class ZoneBanner : MySessionComponentBase
    {
        // ---------- Settings ----------

        // SubtypeId of the sound played with the banner. Empty = no sound
        private const string SoundSubtypeId = "_GFA_UI_ZoneEnter";

        // Shown if the player is in no zone. Empty = no banner
        private const string DefaultName = "Ansion System";

        // Profile SubtypeIds of zones that are treated as if they did not exist
        private readonly HashSet<string> IgnoredZones = new HashSet<string>()
        {
            "GFA_ANS_Zone_Ansion",
        };

        // Times in ticks, 60 = 1 second
        private const int SpawnDelay = 180; // Wait after spawning, until the game stops stuttering
        private const int RepeatDelay = 1800; // The same name is not shown again within this time
        private const int FadeInTime = 30;
        private const int HoldTime = 180;
        private const int FadeOutTime = 60;

        // Positions and sizes are fractions of the screen height, or of the 4:3 area in the middle of the screen for the width
        private const float TopPosition = 0.1f;
        private const float MaxWidth = 0.95f;
        private const float LineThickness = 0.002f;
        private const float LineSpacing = 0.006f;
        private const float ShadowOffset = 0.002f;
        private const float NameScale = 0.667f;
        private const float AurebeshScale = 0.2f;

        private const string NameFont = "GFA_Standard_Large";
        private const string AurebeshFont = "GFA_Aurabesh_Large";
        private readonly Color NameColor = Color.White;
        private readonly Color AurebeshColor = new Color(255, 200, 90);

        // ------------------------------

        private const ushort NetworkId = 47318;

        private class ZoneInfo
        {
            public string Name;
            public string SubtypeId;
            public Vector3D Coords;
            public double Radius;
        }

        private class PlayerState
        {
            public List<ZoneInfo> Zones = new List<ZoneInfo>();
            public string CurrentName; // Null until the first check after joining
            public int SecondsSpawned;
        }

        // Server
        private MESApi _mesApi;
        private bool _watcherRegistered;
        private readonly Dictionary<long, PlayerState> _playerStates = new Dictionary<long, PlayerState>();
        private readonly HashSet<long> _onlinePlayers = new HashSet<long>();
        private readonly List<IMyPlayer> _players = new List<IMyPlayer>();

        // Client
        private readonly MyStringId _lineMaterial = MyStringId.GetOrCompute("SquareSimple");
        private readonly Dictionary<string, int> _lastShown = new Dictionary<string, int>();
        private MyEntity3DSoundEmitter _soundEmitter;
        private string _pendingName;
        private string _bannerName;
        private int _bannerTicks;
        private int _spawnedTicks;

        private int _ticks;

        public override void LoadData()
        {
            if (MyAPIGateway.Session.IsServer)
                _mesApi = new MESApi();
        }

        public override void BeforeStart()
        {
            if (!MyAPIGateway.Utilities.IsDedicated)
                MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(NetworkId, OnMessageReceived);
        }

        protected override void UnloadData()
        {
            if (_mesApi != null)
            {
                _mesApi.RegisterPlayerZoneWatcher(false, OnPlayerZone);
                _mesApi.UnregisterListener();
            }

            if (!MyAPIGateway.Utilities.IsDedicated)
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(NetworkId, OnMessageReceived);

            _soundEmitter?.StopSound(true);
            _soundEmitter = null;
        }

        public override void UpdateAfterSimulation()
        {
            _ticks++;

            if (_mesApi != null && _mesApi.MESApiReady)
            {
                if (!_watcherRegistered)
                {
                    _watcherRegistered = true;
                    _mesApi.RegisterPlayerZoneWatcher(true, OnPlayerZone);
                }

                if (_ticks % 60 == 0)
                    UpdatePlayers();
            }

            if (!MyAPIGateway.Utilities.IsDedicated)
                UpdateBanner();
        }

        // ---------- Server ----------

        private PlayerState GetPlayerState(long playerId)
        {
            PlayerState state;

            if (!_playerStates.TryGetValue(playerId, out state))
            {
                state = new PlayerState();
                _playerStates.Add(playerId, state);
            }

            return state;
        }

        private void OnPlayerZone(long playerId, string zoneName, string zoneSubtypeId, Vector3D zoneCoords, double zoneRadius, bool entered)
        {
            if (string.IsNullOrWhiteSpace(zoneName) || IgnoredZones.Contains(zoneSubtypeId))
                return;

            var zones = GetPlayerState(playerId).Zones;

            if (entered)
                zones.Add(new ZoneInfo { Name = zoneName, SubtypeId = zoneSubtypeId, Coords = zoneCoords, Radius = zoneRadius });
            else
                zones.RemoveAll(zone => zone.SubtypeId == zoneSubtypeId && zone.Coords == zoneCoords);
        }

        private void UpdatePlayers()
        {
            _players.Clear();
            _onlinePlayers.Clear();
            MyAPIGateway.Players.GetPlayers(_players);

            foreach (var player in _players)
            {
                if (player.IsBot || player.SteamUserId == 0)
                    continue;

                _onlinePlayers.Add(player.IdentityId);

                // Dead players keep their zone until they respawn
                if (player.Character == null || player.Character.IsDead)
                    continue;

                var state = GetPlayerState(player.IdentityId);

                // MES needs a moment to report the zones of a player that just joined
                if (state.SecondsSpawned < 3)
                {
                    state.SecondsSpawned++;
                    continue;
                }

                ZoneInfo smallest = null;

                foreach (var zone in state.Zones)
                {
                    if (smallest == null || zone.Radius < smallest.Radius)
                        smallest = zone;
                }

                var name = smallest?.Name ?? DefaultName;

                if (name == state.CurrentName)
                    continue;

                state.CurrentName = name;

                if (string.IsNullOrWhiteSpace(name))
                    continue;

                if (player.IdentityId == MyAPIGateway.Session.Player?.IdentityId)
                    _pendingName = name;
                else
                    MyAPIGateway.Multiplayer.SendMessageTo(NetworkId, Encoding.UTF8.GetBytes(name), player.SteamUserId);
            }

            // Players that left get a banner again when they rejoin
            foreach (var playerId in _playerStates.Keys)
            {
                if (_onlinePlayers.Contains(playerId))
                    continue;

                _playerStates[playerId].CurrentName = null;
                _playerStates[playerId].SecondsSpawned = 0;
            }
        }

        // ---------- Client ----------

        private void OnMessageReceived(ushort id, byte[] data, ulong sender, bool fromServer)
        {
            if (fromServer && data != null)
                _pendingName = Encoding.UTF8.GetString(data);
        }

        private void UpdateBanner()
        {
            var character = MyAPIGateway.Session.Player?.Character;

            if (character == null || character.IsDead)
                _spawnedTicks = 0;
            else if (_spawnedTicks < SpawnDelay)
                _spawnedTicks++;

            if (_bannerName != null)
            {
                _bannerTicks++;

                if (_bannerTicks >= FadeInTime + HoldTime + FadeOutTime)
                    _bannerName = null;
            }

            if (_pendingName == null || _spawnedTicks < SpawnDelay)
                return;

            int lastShown;

            if (_lastShown.TryGetValue(_pendingName, out lastShown) && _ticks - lastShown < RepeatDelay)
            {
                _pendingName = null;
                return;
            }

            // Let the current banner fade out first
            if (_bannerName != null)
            {
                if (_bannerTicks >= FadeInTime)
                    _bannerTicks = Math.Max(_bannerTicks, FadeInTime + HoldTime);

                return;
            }

            _bannerName = _pendingName;
            _bannerTicks = 0;
            _pendingName = null;
            _lastShown[_bannerName] = _ticks;
            PlaySound();
        }

        private void PlaySound()
        {
            if (string.IsNullOrWhiteSpace(SoundSubtypeId))
                return;

            if (_soundEmitter == null)
                _soundEmitter = new MyEntity3DSoundEmitter(null);

            _soundEmitter.PlaySound(new MySoundPair(SoundSubtypeId), stopPrevious: true, alwaysHearOnRealistic: true, force2D: true);
        }

        public override void Draw()
        {
            // HudState 0 = the player has hidden the HUD
            if (_bannerName == null || MyAPIGateway.Utilities.IsDedicated || MyAPIGateway.Session?.Config?.HudState == 0)
                return;

            var fadeIn = MathHelper.Clamp(_bannerTicks / (float)FadeInTime, 0f, 1f);
            var fadeOut = MathHelper.Clamp((FadeInTime + HoldTime + FadeOutTime - _bannerTicks) / (float)FadeOutTime, 0f, 1f);
            var alpha = MathHelper.SmoothStep(0f, 1f, Math.Min(fadeIn, fadeOut));

            var position = new Vector2(0.5f, TopPosition);
            var nameSize = DrawText(NameFont, _bannerName.ToUpper(), position, NameScale, NameColor, alpha);

            position.Y += nameSize.Y + LineSpacing;
            var linePosition = position;
            var lineWidth = nameSize.X;

            position.Y += LineThickness + LineSpacing;

            if (MyScreenSpaceText.IsFontAvailable(AurebeshFont))
            {
                var aurebeshSize = DrawText(AurebeshFont, _bannerName.ToUpper(), position, AurebeshScale, AurebeshColor, alpha);
                lineWidth = (nameSize.X + aurebeshSize.X) / 2f;
            }

            // The line grows from the center, up to the average width of the two texts
            var lineSize = new Vector2(lineWidth * MathHelper.SmoothStep(0f, 1f, fadeIn), LineThickness);
            MyScreenSpaceSprite.Draw(_lineMaterial, linePosition, lineSize, AurebeshColor * alpha, MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_TOP);
        }

        private Vector2 DrawText(string font, string text, Vector2 position, float scale, Color color, float alpha)
        {
            if (!MyScreenSpaceText.IsFontAvailable(font))
                font = MyFontEnum.White;

            var size = MyScreenSpaceText.Measure(font, text, scale);

            if (size.X > MaxWidth)
            {
                scale *= MaxWidth / size.X;
                size = MyScreenSpaceText.Measure(font, text, scale);
            }

            MyScreenSpaceText.Draw(font, text, position + new Vector2(ShadowOffset * 0.75f, ShadowOffset), scale, Color.Black * (alpha * 0.6f), MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_TOP);
            MyScreenSpaceText.Draw(font, text, position, scale, color * alpha, MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_TOP);

            return size;
        }
    }
}
