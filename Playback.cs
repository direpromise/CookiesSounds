using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;

namespace CookiesSounds
{
    internal static class Playback
    {
        private static readonly ConditionalWeakTable<AudioSource, SourceClips> Sources = new ConditionalWeakTable<AudioSource, SourceClips>();
        private static readonly int MenuSeed = Environment.TickCount;
        private static uint scanNumber;

        private sealed class SourceClips
        {
            internal AudioClip Original, Mix;
        }

        internal static bool IsMusic(string name)
        {
            switch (name)
            {
                case "AmbientMusic1": case "AmbientMusic2": case "AmbientMusic3":
                case "BellChimeAmbience": case "CompanyBuildingMusic1": case "DangerousMoodAmbience":
                case "LowAction": case "Menu1": case "RecordPlayerJazz": case "ShipAmbiance1":
                case "IcecreamTruckV2": case "IcecreamTruckFar":
                case "IcecreamTruckV2VehicleDeliveryVer": case "IcecreamTruckV2VehicleDeliveryVerFar":
                case "IntroCompanySpeech": case "HangarDoorOpening": case "DeadlineAlarm":
                    return true;
                default:
                    return false;
            }
        }

        private static AudioClip Choose(SoundPlayer plugin, AudioSource source, SoundBank.Group group)
        {
            if (!group.Enabled.Value || !(group.Music ? plugin.Music.Value : plugin.Effects.Value))
                return null;

            int chance = group.Scan ? plugin.ScanChance.Value : plugin.Chance.Value;
            if (chance == 0)
                return null;

            var round = StartOfRound.Instance;
            int seed = round ? round.randomMapSeed : MenuSeed;
            // Recheck the parent because sources can be moved or pooled across rounds.
            var emitter = source.GetComponentInParent<NetworkObject>();
            ulong id = emitter && emitter.IsSpawned ? emitter.NetworkObjectId : 0;
            return group.Roll(seed, id, group.Scan ? scanNumber++ : 0, chance);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(AudioSource), nameof(AudioSource.PlayOneShot),
            new Type[] { typeof(AudioClip), typeof(float) })]
        private static void OneShot(AudioSource __instance, ref AudioClip __0, ref float __1)
        {
            var plugin = SoundPlayer.Instance;
            if (plugin == null || !__0 || !__instance)
                return;
            var group = plugin.Bank.Resolve(__0);
            if (group == null)
                return;
            var replacement = Choose(plugin, __instance, group);
            if (replacement)
            {
                __0 = replacement;
                __1 *= plugin.Volume.Value / 100f;
                if (group.Scan)
                    __1 *= plugin.ScanVolume.Value / 100f;
            }
        }

        // Keep one original per source. If the game has assigned a different clip,
        // let the new assignment win even when the previous mix is still cached.
        [HarmonyPrefix, HarmonyPatch(typeof(AudioSource), nameof(AudioSource.Play), new Type[] { })]
        private static void PlayMusic(AudioSource __instance)
        {
            var plugin = SoundPlayer.Instance;
            if (plugin == null || !__instance || ReferenceEquals(__instance, plugin.PreviewSource))
                return;
            var assigned = __instance.clip;
            if (!assigned)
                return;

            Sources.TryGetValue(__instance, out var state);
            var original = state != null && assigned == state.Mix ? state.Original : assigned;
            var group = original ? plugin.Bank.Resolve(original) : null;
            var mix = group != null && group.Music ? Choose(plugin, __instance, group) : null;
            if (mix)
            {
                if (state == null)
                    Sources.Add(__instance, state = new SourceClips());
                state.Original = original;
                state.Mix = mix;
                if (assigned != mix)
                    __instance.clip = mix;
            }
            else if (state != null)
            {
                if (original && assigned != original)
                    __instance.clip = original;
                Sources.Remove(__instance);
            }
        }

        [HarmonyPrefix, HarmonyPatch(typeof(LungProp), nameof(LungProp.EquipItem))]
        private static void OnApparatusTaken(LungProp __instance)
        {
            if (__instance.isLungDocked && __instance.IsSpawned)
                SoundPlayer.Instance?.PlayTrack("Apparatus", __instance.NetworkObjectId);
        }
    }
}
