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
        internal sealed class Recording
        {
            internal string Path, Id, Cue, Title, OtherCue;
            internal bool Blocked;
            internal AudioClip Clip;
            internal bool Stream;
        }

        private struct Variant
        {
            internal Recording Sound;
            internal int UpperBound;
        }

        internal sealed class Group
        {
            private readonly List<Variant> variants = new List<Variant>();
            private readonly ulong family, chanceKey;
            private readonly bool singleSource;
            private readonly string cue;
            private int total;
            internal readonly bool Scan, Music, Personal;

            internal readonly ConfigEntry<bool> Enabled;

            internal Group(string key, ConfigEntry<bool> enabled)
            {
                Enabled = enabled;
                cue = key;
                Scan = key == "Scan";
                Music = Playback.IsMusic(key);
                Personal = SoundCategories.Personal(key);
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

            internal void Add(string path, int weight, SoundBank bank, Dictionary<string, Recording> index)
            {
                if (weight < 1 || weight > 1000 || variants.Count >= 4096) return;
                total += weight;
                if (!index.TryGetValue(path, out var sound))
                {
                    sound = new Recording { Path = path, Stream = singleSource && bank.streamTracks };
                    sound.Cue = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(path));
                    if (sound.Cue == "ogg") sound.Cue = "Scan";
                    sound.Title = System.IO.Path.GetFileNameWithoutExtension(path);
                    sound.Id = sound.Cue + "/" + sound.Title;
                    int suffix = sound.Title.LastIndexOf('-');
                    if (sound.Cue != "Scan" && suffix > 0) sound.Title = sound.Title.Substring(0, suffix);
                    bank.Library.Add(sound);
                    index.Add(path, sound);
                    bank.pending.Enqueue(sound);
                }
                // Deduplication shares the bytes and block state, not the
                // category membership. The file may be indexed in either order.
                if (cue != sound.Cue) sound.OtherCue = cue;
                if (!singleSource) sound.Stream = false;
                variants.Add(new Variant { Sound = sound, UpperBound = total });
            }

            internal AudioClip Roll(int seed, ulong id, uint play, int chance)
            {
                if (total <= 0 || chance <= 0 || (chance < 100 && VariantRoll.Pick(seed, id, chanceKey, play, 100) >= chance))
                    return null;
                int roll = VariantRoll.Pick(seed, id, family, play, total);
                for (int i = 0; i < variants.Count; i++)
                    if (roll < variants[i].UpperBound)
                    {
                        // Never reroll a blocked selection. Other clients and future cues keep the same weights.
                        var recording = variants[i].Sound;
                        return recording.Blocked ? null : recording.Clip;
                    }
                return null;
            }

            // A preview walks over the loaded variants without touching gameplay rolls.
            internal AudioClip NextSample(ref int index, out string streamPath)
            {
                streamPath = null;
                for (int i = 0; i < variants.Count; i++)
                {
                    var sample = variants[index].Sound;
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
                {
                    var sound = variant.Sound;
                    if (!sound.Clip) continue;
                    UnityEngine.Object.Destroy(sound.Clip);
                    sound.Clip = null; // A second slot can point to the same recording.
                }
            }
        }

        private readonly Dictionary<string, Group> groups = new Dictionary<string, Group>(StringComparer.Ordinal);
        // Clip names cross the Unity native boundary. Resolve once, including misses,
        // without keeping references to clips unloaded at the end of a scene.
        private readonly ConditionalWeakTable<AudioClip, Group> lookup = new ConditionalWeakTable<AudioClip, Group>();
        private readonly HashSet<UnityWebRequest> loading = new HashSet<UnityWebRequest>();
        private readonly Queue<Recording> pending = new Queue<Recording>();
        private readonly ManualLogSource log;
        internal readonly List<Recording> Library = new List<Recording>();
        private ConfigEntry<string> blacklist;
        private readonly HashSet<string> blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool lowLoad;
        internal void Configure(ConfigEntry<string> entry, bool performance)
        {
            lowLoad = performance;
            if (blacklist != null) blacklist.SettingChanged -= ReloadBlocked;
            blacklist = entry;
            blacklist.SettingChanged += ReloadBlocked;
            ReloadBlocked(null, EventArgs.Empty);
        }

        private void ReloadBlocked(object sender, EventArgs args)
        {
            blocked.Clear();
            foreach (var name in (blacklist.Value ?? "").Split('|'))
                if (!string.IsNullOrWhiteSpace(name)) blocked.Add(name.Trim());
            foreach (var r in Library) r.Blocked = blocked.Contains(r.Id);
            CollectionPanel.InvalidateFilter();
        }

        internal void Toggle(Recording r)
        {
            r.Blocked = !r.Blocked;
            if (r.Blocked) blocked.Add(r.Id);
            else blocked.Remove(r.Id);
            var names = new List<string>(blocked);
            names.Sort(StringComparer.Ordinal);
            blacklist.Value = string.Join("|", names);
        }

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
            // Only needed during indexing. The queue holds one load per physical file.
            var index = new Dictionary<string, Recording>(StringComparer.Ordinal);
            string directory = Path.Combine(folder, "Sounds");
            if (Directory.Exists(directory))
            {
                string[] folders = Directory.GetDirectories(directory);
                Array.Sort(folders, StringComparer.Ordinal);
                // Get the first cue ready during splash without changing any group order.
                foreach (string path in folders)
                    if (Path.GetFileName(path) == "Menu1")
                        Index(path, "Menu1", index);
                foreach (string path in folders)
                    if (Path.GetFileName(path) != "Menu1")
                        Index(path, Path.GetFileName(path), index);
            }
            Index(Path.Combine(folder, "ogg"), "Scan", index);
        }

        private void Index(string path, string key, Dictionary<string, Recording> index)
        {
            if (!Directory.Exists(path))
                return;
            string[] files = Directory.GetFiles(path, "*.ogg");
            // These pairs have identical audio. Sort and weight by the original filenames
            // so clients on older packs still draw exactly the same sample. A physical
            // override takes precedence, including on an in-place manual upgrade.
            string alias = null, source = null;
            if (key == "HangarDoorOpening")
            {
                alias = Path.Combine(path, "Origins6-4.ogg");
                source = Path.Combine(path, "Origins5-4.ogg");
            }
            else if (key == "IcecreamTruckV2VehicleDeliveryVerFar")
            {
                alias = Path.Combine(path, "Fire-Sale-Alternate-25.ogg");
                source = Path.Combine(Path.GetDirectoryName(path), "IcecreamTruckFar", "Fire-Sale-Alternate-8.ogg");
            }
            if (alias != null && !File.Exists(alias) && File.Exists(source))
            {
                Array.Resize(ref files, files.Length + 1);
                files[files.Length - 1] = alias;
            }
            else alias = null;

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
                group.Add(file == alias ? source : file, weight, this, index);
            }
        }

        internal IEnumerator Load(MonoBehaviour owner)
        {
            int count = pending.Count;
            var tasks = new Coroutine[Math.Min(lowLoad ? 2 : 6, count)];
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
                var sound = pending.Dequeue();
                UnityWebRequest request = null;
                UnityWebRequestAsyncOperation operation;
                try
                {
                    request = UnityWebRequestMultimedia.GetAudioClip(new Uri(sound.Path).AbsoluteUri, AudioType.OGGVORBIS);
                    var handler = (DownloadHandlerAudioClip)request.downloadHandler;
                    if (sound.Stream)
                        handler.streamAudio = true;
                    else
                        handler.compressed = true;
                    operation = request.SendWebRequest();
                }
                catch (Exception ex)
                {
                    request?.Dispose();
                    log.LogWarning($"Using original sound for {sound.Path}: {ex.Message}");
                    sound.Path = null;
                    continue;
                }
                loading.Add(request);
                try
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
                        clip.name = "CookiesSounds/" + Path.GetFileNameWithoutExtension(sound.Path);
                        sound.Clip = clip;
                        loaded++;
                    }
                    catch (Exception ex)
                    {
                        if (clip) UnityEngine.Object.Destroy(clip);
                        log.LogWarning($"Using original sound for {sound.Path}: {ex.Message}");
                    }
                    if (!sound.Stream || !sound.Clip) sound.Path = null;
                }
                finally
                {
                    if (loading.Remove(request)) request.Dispose();
                }
            }
        }

        internal Group Resolve(AudioClip clip)
        {
            if (!clip) return null;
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
            if (blacklist != null) blacklist.SettingChanged -= ReloadBlocked;
            blacklist = null;
            // Unity can stop a loader between yields without disposing its iterator.
            foreach (var request in loading) request.Dispose();
            loading.Clear();
            foreach (var group in groups.Values)
                group.Release();
            pending.Clear();
            groups.Clear();
            Library.Clear();
            blocked.Clear();
        }
    }
}
