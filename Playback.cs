using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using CookiesShared;
using Unity.Netcode;
using UnityEngine;

namespace CookiesSounds
{
    internal static class Playback
    {
        private static ConditionalWeakTable<AudioSource, SourceClips> Sources = new ConditionalWeakTable<AudioSource, SourceClips>();
        private static int generation;
        internal static void InvalidateEmitters()
        {
            generation++;
            mixed.RemoveWhere(Destroyed);
        }

        private static bool Destroyed(AudioSource source) => !source;

        internal static void Reset()
        {
            scanNumber = 0;
            InvalidateEmitters();
            // Preserve the original music on persistent sources between scenes.
            foreach (var source in mixed)
            {
                if (source && Sources.TryGetValue(source, out var state) && state.Original && source.clip == state.Mix)
                    source.clip = state.Original;
            }
            mixed.Clear();
            Sources = new ConditionalWeakTable<AudioSource, SourceClips>();
        }

        internal static void Install(Harmony harmony, BepInEx.Logging.ManualLogSource log)
        {
            ClientRuntime.Hook(harmony, log, typeof(AudioSource), "PlayOneShot", typeof(Playback), nameof(OneShot),
                true, new[] { typeof(AudioClip), typeof(float) });
            ClientRuntime.Hook(harmony, log, typeof(AudioSource), "Play", typeof(Playback), nameof(PlayMusic),
                true, Type.EmptyTypes);
            ClientRuntime.Hook(harmony, log, typeof(LungProp), "EquipItem", typeof(Playback), nameof(OnApparatusTaken),
                true, Type.EmptyTypes);
            ClientRuntime.Hook(harmony, log, typeof(StartOfRound), "OnDestroy", typeof(Playback), nameof(Leave), true);
        }

        private static void Leave()
        {
            var player = SoundPlayer.Instance;
            if (player) player.ResetPlayback();
            else Reset();
        }

        private static readonly System.Collections.Generic.HashSet<AudioSource> mixed =
            new System.Collections.Generic.HashSet<AudioSource>();
        private static readonly int MenuSeed = Environment.TickCount;
        private static uint scanNumber;

        private sealed class SourceClips
        {
            internal AudioClip Original, Mix;
            private Transform transform, parent, root;
            internal GameNetcodeStuff.PlayerControllerB Actor;
            private NetworkObject emitter;
            private int revision = -1;

            // Resolve once per source and invalidate when a pooled source moves.
            internal ulong EmitterId(AudioSource source)
            {
                if (!transform || revision != generation || parent != transform.parent || root != transform.root ||
                    (!ReferenceEquals(emitter, null) && (!emitter || !transform.IsChildOf(emitter.transform))))
                    Bind(source);
                return emitter && emitter.IsSpawned ? emitter.NetworkObjectId : 0;
            }

            private void Bind(AudioSource source)
            {
                transform = source.transform;
                parent = transform.parent;
                root = transform.root;
                emitter = source.GetComponentInParent<NetworkObject>();
                Actor = emitter ? emitter.GetComponent<GameNetcodeStuff.PlayerControllerB>() : null;
                revision = generation;
            }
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
            ulong id = 0;
            if (round)
            {
                if (!Sources.TryGetValue(source, out var binding))
                    Sources.Add(source, binding = new SourceClips());
                id = binding.EmitterId(source);
                if (group.Personal && (!binding.Actor || binding.Actor != ClientRuntime.Local)) return null;
                if (group.Scan && !ClientRuntime.InGameplay(ClientRuntime.Local)) return null;
            }
            else if (group.Personal || group.Scan) return null;
            return group.Roll(seed, id, group.Scan ? scanNumber++ : 0, chance);
        }

        private static void OneShot(AudioSource __instance, ref AudioClip __0, ref float __1)
        {
            try
            {
                var plugin = SoundPlayer.Instance;
                if (!plugin || plugin.Bank == null || !__0 || !__instance)
                    return;
                var group = plugin.Bank.Resolve(__0);
                if (group == null)
                    return;
                var replacement = Choose(plugin, __instance, group);
                if (replacement)
                {
                    float gain = plugin.Volume.Value / 100f;
                    if (group.Scan) gain *= plugin.ScanVolume.Value / 100f;
                    __0 = replacement;
                    __1 *= gain;
                }
            }
            catch (Exception e) { ClientRuntime.WarnOnce("Keeping original one-shot audio.", e); }
        }

        // Keep one original per source. If the game has assigned a different clip,
        // let the new assignment win even when the previous mix is still cached.
        private static void PlayMusic(AudioSource __instance)
        {
            try { Mix(__instance); }
            catch (Exception e) { ClientRuntime.WarnOnce("Keeping original music.", e); }
        }

        private static void Mix(AudioSource __instance)
        {
            var plugin = SoundPlayer.Instance;
            if (!plugin || plugin.Bank == null || !__instance || ReferenceEquals(__instance, plugin.PreviewSource))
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
                if (state == null && !Sources.TryGetValue(__instance, out state))
                    Sources.Add(__instance, state = new SourceClips());
                mixed.Add(__instance);
                state.Original = original;
                state.Mix = mix;
                if (assigned != mix)
                    __instance.clip = mix;
            }
            else if (state != null && !ReferenceEquals(state.Mix, null))
            {
                if (original && assigned != original)
                    __instance.clip = original;
                state.Mix = state.Original = null;
                mixed.Remove(__instance);
            }
        }

        private static void OnApparatusTaken(LungProp __instance)
        {
            var player = SoundPlayer.Instance;
            if (!player || !__instance || !__instance.isLungDocked || !__instance.IsSpawned ||
                !__instance.IsOwner || !ClientRuntime.InGameplay(__instance.playerHeldBy)) return;
            try { player.PlayTrack("Apparatus", __instance.NetworkObjectId); }
            catch (Exception e) { ClientRuntime.WarnOnce("Skipping apparatus soundtrack.", e); }
        }
    }
}
