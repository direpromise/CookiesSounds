using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using CookiesShared;
using HarmonyLib;
using UnityEngine;

namespace CookiesSounds
{
    [BepInPlugin(Guid, "CookiesSounds", Version)]
    [BepInDependency(ModMenu.Id, BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        private const string Guid = "ChocolateCookies.CookiesSounds";
        internal const string Version = "2.2.9";
        // BepInEx owns the plugin object. Only use it to collect startup data.
        private void Awake()
        {
            var config = Config;
            var logger = Logger;
            var location = Info.Location;
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += CreatePlayer;

            void CreatePlayer(UnityEngine.SceneManagement.Scene scene, UnityEngine.SceneManagement.LoadSceneMode mode)
            {
                UnityEngine.SceneManagement.SceneManager.sceneLoaded -= CreatePlayer;
                if (SoundPlayer.Instance) return;
                var root = new GameObject("CookiesSounds playback");
                try
                {
                    UnityEngine.Object.DontDestroyOnLoad(root);
                    root.AddComponent<SoundPlayer>().Initialize(config, logger, location);
                }
                catch (Exception error)
                {
                    UnityEngine.Object.Destroy(root);
                    logger.LogError("CookiesSounds initialization failed. " + error);
                }
            }
        }
    }

    // Only this mod-owned object hosts the audio sources, loaders and timers.
    internal sealed class SoundPlayer : MonoBehaviour
    {
        private readonly Harmony harmony = new Harmony("ChocolateCookies.CookiesSounds");
        internal static SoundPlayer Instance;
        internal ConfigFile Config { get; private set; }
        internal SoundBank Bank;
        internal ConfigEntry<bool> Effects, Music;
        internal ConfigEntry<int> Chance, ScanChance, ScanVolume, Volume, EscapeVolume;
        private SoundPreview preview;
        internal AudioSource PreviewSource => preview?.Source;
        private ConfigEntry<bool> activeTrack;
        private AudioSource soundtrack;
        private bool alert;
        private float nextAlertCheck;
        private float lastTrackVolume;

        private ConfigEntry<int> Percent(string section, string name, int value, string description) =>
            Config.Bind(section, name, value, new ConfigDescription(description, new AcceptableValueRange<int>(0, 100)));

        internal void Initialize(ConfigFile config, ManualLogSource Logger, string location)
        {
            Config = config;
            Effects = Config.Bind("Sound effects", "Enable sound effects", true,
                "Use the weighted sound pack. For matching rolls, use the same files and chances as your friends.");
            Chance = Percent("Sound effects", "Pack chance (%)", 100,
                "Chance to roll the weighted pack on each cue. Some groups include the original recording.");
            ScanChance = Percent("Sound effects", "Custom scan chance (%)", 50,
                "Chance of a custom ping when you add Ogg Vorbis files to the ogg folder. Leave it empty for the original ping.");
            ScanVolume = Percent("Sound effects", "Custom scan volume (%)", 100,
                "Adjust replacement scanner pings independently, after the one-shot volume.");
            Volume = Percent("Sound effects", "One-shot volume (%)", 100,
                "Volume of replacement one-shots relative to the game. Changes apply at the next sound.");
            Music = Config.Bind("Music", "Music and ambience", true,
                "Use the music and ambience mixes starting with the next cue.");
            EscapeVolume = Percent("Music", "Escape music volume (%)", 50,
                "Local music for apparatus removal and ship departure. Set to zero to turn it off.");
            var streaming = Config.Bind("Music", "Stream solo tracks", true,
                "Use less memory for single-source tracks. Disable if another mod plays duplicate tracks. Restart to apply.");
            var lowLoad = Config.Bind("Performance", "Performance mode", false,
                "Limit background sound loading to two simultaneous files and stream solo music on next launch.");
            var blacklist = Config.Bind("Library", "Blocked recordings", "",
                "Local choices from the sound blacklist. Entries are group/recording separated by |. Changes apply on the next play.");
            var controls = new List<ConfigEntryBase> { Effects, Chance, ScanChance, ScanVolume, Volume, Music, EscapeVolume };
            var categories = new SoundCategories(Config, controls);
            ModMenu.RegisterWithRestart(Logger, "Choose sound categories and preview clips locally. Shared cues use the host's round seed.",
                new[] { streaming, lowLoad }, controls.ToArray());
            try
            {
                Instance = this;
                Bank = new SoundBank(Path.GetDirectoryName(location), Logger, streaming.Value || lowLoad.Value, categories);
                Bank.Configure(blacklist, lowLoad.Value);
                preview = new SoundPreview(this, Logger);
                soundtrack = gameObject.AddComponent<AudioSource>();
                soundtrack.playOnAwake = false;
                soundtrack.spatialBlend = 0;
                Playback.Install(harmony, Logger);
                UnityEngine.SceneManagement.SceneManager.activeSceneChanged += SceneChanged;
                StartCoroutine(Bank.Load(this));
            }
            catch (Exception ex)
            {
                Logger.LogError("Cannot initialize the sound pack. " + ex);
                Destroy(gameObject);
            }
        }

        private void SceneChanged(UnityEngine.SceneManagement.Scene oldScene, UnityEngine.SceneManagement.Scene newScene)
        {
            if (!StartOfRound.Instance) ResetPlayback();
            else Playback.InvalidateEmitters();
        }

        internal void ResetPlayback()
        {
            alert = false;
            nextAlertCheck = 0;
            ClientRuntime.ResetWarnings();
            activeTrack = null;
            preview?.Stop();
            if (soundtrack)
            {
                soundtrack.Stop();
                soundtrack.clip = null;
            }
            Playback.Reset();
        }

        internal void PlayTrack(string group, ulong id)
        {
            var round = StartOfRound.Instance;
            if (!round || !ClientRuntime.Local || !soundtrack || !Music.Value ||
                round.inShipPhase || round.shipIsLeaving || Bank == null || EscapeVolume.Value == 0)
                return;
            var track = Bank.GetGroup(group);
            if (track == null || !track.Enabled.Value)
                return;
            AudioClip clip = track.Roll(round.randomMapSeed, id, 0, 100);
            if (clip)
            {
                activeTrack = track.Enabled;
                lastTrackVolume = EscapeVolume.Value / 100f;
                soundtrack.volume = lastTrackVolume;
                soundtrack.clip = clip;
                soundtrack.Play();
            }
        }

        private void Update()
        {
            preview?.CheckMenu();
            if (!soundtrack) return;
            // Volumes and death still update immediately while music is audible.
            if (!soundtrack.isPlaying)
            {
                if (Time.unscaledTime < nextAlertCheck) return;
                nextAlertCheck = Time.unscaledTime + .1f;
            }
            var round = StartOfRound.Instance;
            var player = ClientRuntime.Local;
            bool active = round && player && Music.Value && !round.inShipPhase && !round.shipIsLeaving;
            bool leaving = round && !round.inShipPhase && !round.shipIsLeaving &&
                TimeOfDay.Instance && TimeOfDay.Instance.shipLeavingAlertCalled;
            if (!leaving) alert = false;
            else if (!alert)
            {
                // Wait out an overlapping apparatus track, but never retry a
                // disabled, muted, blocked or missed roll within this alert.
                var escape = Bank?.GetGroup("Escape");
                if (!active || EscapeVolume.Value == 0 || escape == null || !escape.Enabled.Value)
                    alert = true;
                else if (!soundtrack.isPlaying)
                {
                    alert = true;
                    try { PlayTrack("Escape", 0); }
                    catch (Exception ex) { ClientRuntime.WarnOnce("Skipping departure soundtrack.", ex); }
                }
            }

            if (!soundtrack.isPlaying)
                return;
            if (!active || EscapeVolume.Value == 0 || activeTrack == null || !activeTrack.Value)
            {
                soundtrack.Stop();
                return;
            }
            float volume = EscapeVolume.Value / 100f * (player.isInHangarShipRoom ? .4f : 1f)
                * (player.isCrouching ? .5f : 1f);
            if (volume != lastTrackVolume)
                soundtrack.volume = lastTrackVolume = volume;
        }

        private void OnDestroy()
        {
            UnityEngine.SceneManagement.SceneManager.activeSceneChanged -= SceneChanged;
            if (ReferenceEquals(Instance, this)) Instance = null;
            harmony.UnpatchSelf();
            Playback.Reset();
            preview?.Release();
            StopAllCoroutines();
            if (soundtrack) Destroy(soundtrack);
            Bank?.Release();
        }
    }
}
