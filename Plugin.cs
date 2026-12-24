using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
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
        internal const string Version = "2.2.4";
        private readonly Harmony harmony = new Harmony(Guid);
        internal static Plugin Instance;
        internal SoundBank Bank;
        internal ConfigEntry<bool> Effects, Music;
        internal ConfigEntry<int> Chance, ScanChance, ScanVolume, Volume, EscapeVolume;
        private SoundPreview preview;
        internal AudioSource PreviewSource => preview?.Source;
        private ConfigEntry<bool> activeTrack;
        private AudioSource soundtrack;
        private bool alert;
        private float lastTrackVolume;

        private ConfigEntry<int> Percent(string section, string name, int value, string description) =>
            Config.Bind(section, name, value, new ConfigDescription(description, new AcceptableValueRange<int>(0, 100)));

        private void Awake()
        {
            StartCoroutine(PluginStartup.KeepThroughSplash());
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
            var controls = new List<ConfigEntryBase> { Effects, Chance, ScanChance, ScanVolume, Volume, Music, EscapeVolume };
            var categories = new SoundCategories(Config, controls);
            ModMenu.RegisterWithRestart(Logger, "Choose sound categories and preview clips locally. Shared cues use the host's round seed.",
                streaming, controls.ToArray());
            try
            {
                Instance = this;
                Bank = new SoundBank(Path.GetDirectoryName(Info.Location), Logger, streaming.Value, categories);
                preview = new SoundPreview(this, Logger);
                soundtrack = gameObject.AddComponent<AudioSource>();
                soundtrack.playOnAwake = false;
                soundtrack.spatialBlend = 0;
                harmony.PatchAll(typeof(Playback));
                StartCoroutine(Bank.Load(this));
            }
            catch (Exception ex)
            {
                Logger.LogError("Cannot initialize the sound pack. " + ex);
                harmony.UnpatchSelf();
            }
        }

        internal void PlayTrack(string group, ulong id)
        {
            var round = StartOfRound.Instance;
            if (!round || !soundtrack || EscapeVolume.Value == 0)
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
            if (!soundtrack)
                return;

            var round = StartOfRound.Instance;
            var player = round ? round.localPlayerController : null;
            bool active = round && !round.inShipPhase && !round.shipIsLeaving && player && !player.isPlayerDead;
            bool leaving = active && TimeOfDay.Instance && TimeOfDay.Instance.shipLeavingAlertCalled;
            if (leaving && !alert && !soundtrack.isPlaying)
                PlayTrack("Escape", 0);
            alert = leaving;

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
            harmony.UnpatchSelf();
            preview?.Release();
            StopAllCoroutines();
            if (soundtrack) Destroy(soundtrack);
            Bank?.Release();
            Instance = null;
        }
    }
}
