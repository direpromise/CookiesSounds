using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using BepInEx.Logging;
using CookiesShared;
using UnityEngine;
using UnityEngine.Networking;

namespace CookiesSounds
{
    internal sealed class SoundBank
    {
        private sealed class Variant
        {
            internal string Path;
            internal int UpperBound;
            internal AudioClip Clip;
            internal bool Stream;
        }

        internal sealed class Group
        {
            private readonly List<Variant> variants = new List<Variant>();
            private readonly ulong family, chanceKey;
            private readonly bool singleSource;
            private int total;
            internal readonly bool Scan, Music;

            internal readonly ConfigEntry<bool> Enabled;

            internal Group(string key, ConfigEntry<bool> enabled)
            {
                Enabled = enabled;
                Scan = key == "Scan";
                Music = Playback.IsMusic(key);
                // Unity allows only one concurrent voice per streamed clip. Keep
                // shared effects (including long ones) and spatial sources overlap-safe.
                singleSource = key == "Escape" || key == "Apparatus" || key == "Menu1" ||
                    key == "IntroCompanySpeech" || key == "CompanyBuildingMusic1" ||
                    key == "AmbientMusic1" || key == "AmbientMusic2" || key == "AmbientMusic3";
                // Keep the original roll and near/far pairing even if some files fail to load.
                if (key == "IcecreamTruckFar") key = "IcecreamTruckV2";
                if (key == "IcecreamTruckV2VehicleDeliveryVerFar") key = "IcecreamTruckV2VehicleDeliveryVer";
                if (key == "ClownHornFar") key = "ClownHorn1";
                family = VariantRoll.Hash(key);
                chanceKey = VariantRoll.Hash(key + "/chance");
            }

            internal void Add(string path, int weight, SoundBank bank)
            {
                total = checked(total + weight);
                var variant = new Variant { Path = path, UpperBound = total, Stream = singleSource && bank.streamTracks };
                variants.Add(variant);
                bank.pending.Enqueue(variant);
            }

            internal AudioClip Roll(int seed, ulong id, uint play, int chance)
            {
                if (chance <= 0 || (chance < 100 && VariantRoll.Pick(seed, id, chanceKey, play, 100) >= chance))
                    return null;
                int roll = VariantRoll.Pick(seed, id, family, play, total);
                for (int i = 0; i < variants.Count; i++)
                    if (roll < variants[i].UpperBound)
                        return variants[i].Clip;
                return null;
            }

            // A preview walks over the loaded variants without touching gameplay rolls.
            internal AudioClip NextSample(ref int index, out string streamPath)
            {
                streamPath = null;
                for (int i = 0; i < variants.Count; i++)
                {
                    var sample = variants[index];
                    index = (index + 1) % variants.Count;
                    if (!sample.Clip) continue;
                    if (sample.Stream) streamPath = sample.Path;
                    return sample.Clip;
                }
                return null;
            }

            internal void Release()
            {
                foreach (var variant in variants)
                    if (variant.Clip)
                        UnityEngine.Object.Destroy(variant.Clip);
            }
        }

        private readonly Dictionary<string, Group> groups = new Dictionary<string, Group>(StringComparer.Ordinal);
        // Clip names cross the Unity native boundary. Resolve once, including misses,
        // without keeping references to clips unloaded at the end of a scene.
        private readonly ConditionalWeakTable<AudioClip, Group> lookup = new ConditionalWeakTable<AudioClip, Group>();
        private readonly Queue<Variant> pending = new Queue<Variant>();
        private readonly ManualLogSource log;
        private int loaded;
        private readonly bool streamTracks;

        private readonly SoundCategories categories;
        internal IEnumerable<string> Keys => groups.Keys;
        internal Group GetGroup(string key) => groups.TryGetValue(key, out var group) ? group : null;

        internal SoundBank(string folder, ManualLogSource log, bool streamTracks, SoundCategories categories)
        {
            this.categories = categories;
            this.log = log;
            this.streamTracks = streamTracks;
            string directory = Path.Combine(folder, "Sounds");
            if (Directory.Exists(directory))
            {
                string[] folders = Directory.GetDirectories(directory);
                Array.Sort(folders, StringComparer.Ordinal);
                // Get the first cue ready during splash without changing any group order.
                foreach (string path in folders)
                    if (Path.GetFileName(path) == "Menu1")
                        Index(path, "Menu1");
                foreach (string path in folders)
                    if (Path.GetFileName(path) != "Menu1")
                        Index(path, Path.GetFileName(path));
            }
            Index(Path.Combine(folder, "ogg"), "Scan");
        }

        private void Index(string path, string key)
        {
            if (!Directory.Exists(path))
                return;
            string[] files = Directory.GetFiles(path, "*.ogg");
            Array.Sort(files, StringComparer.Ordinal);
            groups.TryGetValue(key, out var group);
            foreach (string file in files)
            {
                string label = Path.GetFileNameWithoutExtension(file);
                // Ignore the two retired files if a manual upgrade left them on disk.
                if (key == "Scan" &&
                    (label.Equals("rt_scanner_signal_01", StringComparison.OrdinalIgnoreCase) ||
                     label.Equals("High Pitched rt_scanner_signal_01", StringComparison.OrdinalIgnoreCase)))
                    continue;
                int weight = 1;
                int dash = label.LastIndexOf('-');
                if (key != "Scan" && dash >= 0 &&
                    (!int.TryParse(label.Substring(dash + 1), out weight) || weight < 1 || weight > 1000))
                {
                    log.LogWarning("Skipping invalid weight: " + file);
                    continue;
                }
                if (group == null)
                    groups.Add(key, group = new Group(key, categories.For(key)));
                group.Add(file, weight, this);
            }
        }

        internal IEnumerator Load(MonoBehaviour owner)
        {
            int count = pending.Count;
            var tasks = new Coroutine[Math.Min(6, count)];
            for (int i = 0; i < tasks.Length; i++)
                tasks[i] = owner.StartCoroutine(LoadWorker());
            foreach (var task in tasks)
                if (task != null)
                    yield return task;
            log.LogInfo($"Loaded {loaded}/{count} clips in {groups.Count} sound groups.");
        }

        private IEnumerator LoadWorker()
        {
            while (pending.Count > 0)
            {
                var variant = pending.Dequeue();
                UnityWebRequest request = null;
                UnityWebRequestAsyncOperation operation;
                try
                {
                    request = UnityWebRequestMultimedia.GetAudioClip(new Uri(variant.Path).AbsoluteUri, AudioType.OGGVORBIS);
                    var handler = (DownloadHandlerAudioClip)request.downloadHandler;
                    if (variant.Stream)
                        handler.streamAudio = true;
                    else
                        handler.compressed = true;
                    operation = request.SendWebRequest();
                }
                catch (Exception ex)
                {
                    request?.Dispose();
                    log.LogWarning($"Using original sound for {variant.Path}: {ex.Message}");
                    variant.Path = null;
                    continue;
                }
                using (request)
                {
                    yield return operation;
                    AudioClip clip = null;
                    try
                    {
                        if (request.result != UnityWebRequest.Result.Success)
                            throw new IOException(request.error);
                        clip = DownloadHandlerAudioClip.GetContent(request);
                        if (!clip || clip.samples <= 0 || clip.loadState == AudioDataLoadState.Failed)
                            throw new InvalidDataException("No playable audio.");
                        clip.name = "CookiesSounds/" + Path.GetFileNameWithoutExtension(variant.Path);
                        variant.Clip = clip;
                        loaded++;
                    }
                    catch (Exception ex)
                    {
                        if (clip) UnityEngine.Object.Destroy(clip);
                        log.LogWarning($"Using original sound for {variant.Path}: {ex.Message}");
                    }
                    if (!variant.Stream || !variant.Clip) variant.Path = null;
                }
            }
        }

        internal Group Resolve(AudioClip clip)
        {
            if (!lookup.TryGetValue(clip, out var group))
            {
                groups.TryGetValue(clip.name, out group);
                lookup.Add(clip, group);
            }
            return group;
        }

        internal AudioClip Pick(string key, int seed, ulong id, uint play, int chance = 100) =>
            groups.TryGetValue(key, out var group) ? group.Roll(seed, id, play, chance) : null;

        internal void Release()
        {
            foreach (var group in groups.Values)
                group.Release();
            pending.Clear();
            groups.Clear();
        }
    }
}
