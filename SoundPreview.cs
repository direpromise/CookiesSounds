using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using BepInEx.Logging;
using CookiesShared;
using HarmonyLib;
using LethalConfig;
using LethalConfig.ConfigItems;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace CookiesSounds
{
    internal sealed class SoundPreview
    {
        private readonly SoundPlayer plugin;
        private readonly ManualLogSource log;
        private readonly Dictionary<string, SoundBank.Group> choices = new Dictionary<string, SoundBank.Group>();
        private SoundBank.Group current;
        private int nextIndex;
        private Coroutine timer;
        private UnityWebRequest request;
        private AudioClip temporary;
        internal AudioSource Source { get; private set; }
        private List<CollectionPanel.Entry> entries;
        private Func<int> previewVolume;
        private bool inRound;
        private GameNetcodeStuff.PlayerControllerB listener;

        // Also covers the original LethalConfig Play next button, which has
        // no Cookies panel to receive a close callback.
        internal void CheckMenu()
        {
            if (inRound && (!listener || listener != ClientRuntime.Local ||
                !listener.quickMenuManager || !listener.quickMenuManager.isMenuOpen)) Stop();
        }

        internal SoundPreview(SoundPlayer plugin, ManualLogSource log)
        {
            this.plugin = plugin;
            this.log = log;
            if (!Chainloader.PluginInfos.ContainsKey(ModMenu.Id))
                return;
            try
            {
                var names = new List<string>();
                foreach (string key in plugin.Bank.Keys)
                {
                    string label = Label(key);
                    while (choices.ContainsKey(label)) label += " (" + key + ")";
                    choices.Add(label, plugin.Bank.GetGroup(key));
                    names.Add(label);
                }
                if (names.Count == 0) return;
                names.Sort(StringComparer.Ordinal);
                var cue = plugin.Config.Bind("Preview", "Sound", choices.ContainsKey("Gift opening") ? "Gift opening" : names[0],
                    new ConfigDescription("Choose a cue. Play next cycles through its recordings without changing gameplay.",
                        new AcceptableValueList<string>(names.ToArray())));
                var volume = plugin.Config.Bind("Preview", "Preview volume (%)", 35,
                    new ConfigDescription("Only affects previews. Each sample lasts up to eight seconds.",
                        new AcceptableValueRange<int>(0, 100)));
                AddControls(cue, volume);
                ModMenu.Button(log, "Preview", "Individual sound blacklist",
                    "Listen to each clip and block it locally. Selections save immediately. A muted roll keeps the original game sound.",
                    "Browse recordings", Library);
                SceneManager.activeSceneChanged += OnSceneChanged;
            }
            catch (Exception ex)
            {
                log.LogWarning("Preview controls unavailable. " + ex.Message);
            }
        }

        private static string Label(string key)
        {
            switch (key)
            {
                case "OpenBox": return "Gift opening";
                case "Scan": return "Scanner ping";
                case "Apparatus": return "Apparatus music";
                case "Escape": return "Departure music";
                case "Menu1": return "Menu music";
                default: return Regex.Replace(key, "(?<=[a-z])(?=[A-Z0-9])", " ");
            }
        }

        // LethalConfig stages unsaved choices. Read those on click so a preview
        // never commits other menu edits. Fall back to the saved values on older APIs.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void AddControls(ConfigEntry<string> cue, ConfigEntry<int> volume)
        {
            var dropdown = new TextDropDownConfigItem(cue, false);
            var slider = new IntSliderConfigItem(volume, false);
            // Unity InputSystem scans fields on compiler-generated closures even when
            // LethalConfig is absent. Keep optional types confined to this method.
            object stagedCue = dropdown, stagedVolume = slider;
            var pending = AccessTools.Property(typeof(BaseConfigItem), "CurrentBoxedValue");
            previewVolume = () => (SettingsPanel.Draft(volume) ?? pending?.GetValue(stagedVolume)) is int currentLevel ? currentLevel : volume.Value;
            ModMenu.Track(cue, dropdown);
            ModMenu.Track(volume, slider);
            ModMenu.Preview = Play;
            ModMenu.Stop = Stop;
            LethalConfigManager.AddConfigItem(new GenericButtonConfigItem("Preview", "Hear a sample",
                "Play one recording locally. Click again for the next variant.", "Play next", () =>
                {
                    var name = pending?.GetValue(stagedCue) as string ?? cue.Value;
                    var level = previewVolume();
                    Play(name, level);
                }));
            LethalConfigManager.AddConfigItem(new GenericButtonConfigItem("Preview", "Stop sample",
                "Stop only the preview.", "Stop", Stop));
        }

        private bool IsPreviewing() => request != null || (Source && Source.isPlaying);

        // The dropdown's labels are persisted in the config. Only shorten the
        // captions in the browser, where the original cue ID is still searchable.
        private static string BrowserLabel(string cue)
        {
            switch (cue)
            {
                case "IcecreamTruckV2VehicleDeliveryVer": return "Vehicle delivery";
                case "IcecreamTruckV2VehicleDeliveryVerFar": return "Vehicle delivery (far)";
                default: return Label(cue);
            }
        }

        private void Library()
        {
            if (entries != null)
            {
                CollectionPanel.Open("SOUND BROWSER", entries, Stop, IsPreviewing);
                return;
            }
            var labels = new Dictionary<string, string>(StringComparer.Ordinal);
            entries = new List<CollectionPanel.Entry>(plugin.Bank.Library.Count);
            foreach (var recording in plugin.Bank.Library)
            {
                if (!labels.TryGetValue(recording.Cue, out var label))
                    labels[recording.Cue] = label = BrowserLabel(recording.Cue);
                var alias = recording.OtherCue == null ? null : BrowserLabel(recording.OtherCue);
                entries.Add(new CollectionPanel.Entry
                {
                    Label = alias == null ? recording.Title : recording.Title + " (shared)",
                    Group = label, Alias = alias,
                    Search = recording.Id + ".ogg" + (alias == null ? "" : " " + recording.OtherCue + " " + alias),
                    Hear = () => { Stop(); Listen(recording.Clip, recording.Stream ? recording.Path : null, previewVolume()); },
                    Toggle = () => plugin.Bank.Toggle(recording),
                    Blocked = () => recording.Blocked
                });
            }
            entries.Sort((a,b) => a.Group == b.Group ? string.CompareOrdinal(a.Label,b.Label) : string.CompareOrdinal(a.Group,b.Group));
            CollectionPanel.Open("SOUND BROWSER", entries, Stop, IsPreviewing);
        }

        private void Play(string name, int volume)
        {
            Stop();
            if (!plugin || string.IsNullOrEmpty(name) || volume <= 0 || !choices.TryGetValue(name, out var group)) return;
            if (group != current)
            {
                nextIndex = 0;
                current = group;
            }
            var clip = group.NextSample(ref nextIndex, out var path);
            Listen(clip, path, volume);
        }

        private void Listen(AudioClip clip, string path, int volume)
        {
            if (!clip || volume <= 0)
            {
                if (!clip) log.LogWarning("This sample is not loaded yet.");
                return;
            }
            inRound = StartOfRound.Instance;
            listener = inRound ? ClientRuntime.Local : null;
            if (inRound && (!listener || !listener.quickMenuManager || !listener.quickMenuManager.isMenuOpen))
            {
                Stop();
                return;
            }
            if (!Source)
            {
                Source = plugin.gameObject.AddComponent<AudioSource>();
                Source.playOnAwake = false;
                Source.spatialBlend = 0;
                Source.ignoreListenerPause = true;
            }
            Source.volume = Mathf.Clamp01(volume * .01f);
            if (path == null)
            {
                StartSample(clip);
                return;
            }

            // Stream a private copy. Reusing Unity's single voice would cut off
            // a menu or escape track that happens to be playing the same recording.
            try
            {
                request = UnityWebRequestMultimedia.GetAudioClip(new Uri(path).AbsoluteUri, AudioType.OGGVORBIS);
                ((DownloadHandlerAudioClip)request.downloadHandler).streamAudio = true;
                timer = plugin.StartCoroutine(LoadSample(request.SendWebRequest()));
            }
            catch (Exception ex)
            {
                Stop();
                log.LogWarning("Cannot preview " + clip.name + ". " + ex.Message);
            }
        }

        private IEnumerator LoadSample(UnityWebRequestAsyncOperation loading)
        {
            var activeRequest = request;
            yield return loading;
            if (activeRequest == null || !ReferenceEquals(request, activeRequest)) yield break;
            timer = null;
            CheckMenu();
            if (request == null) yield break;
            try
            {
                if (request.result != UnityWebRequest.Result.Success) throw new IOException(request.error);
                temporary = DownloadHandlerAudioClip.GetContent(request);
                if (!temporary) throw new InvalidDataException("No audio clip.");
                temporary.name = "CookiesSounds/Preview";
                StartSample(temporary);
            }
            catch (Exception ex)
            {
                Stop();
                log.LogWarning("Cannot preview this track. " + ex.Message);
            }
            finally
            {
                request?.Dispose();
                request = null;
            }
        }

        private void StartSample(AudioClip clip)
        {
            if (!plugin || !Source || !clip) return;
            Source.clip = clip;
            Source.Play();
            timer = plugin.StartCoroutine(EndSample(Mathf.Min(8f, clip.length + .1f)));
        }

        private IEnumerator EndSample(float seconds)
        {
            yield return new WaitForSecondsRealtime(seconds);
            timer = null;
            Stop();
        }

        private void OnSceneChanged(Scene before, Scene after) => Stop();

        internal void Stop()
        {
            inRound = false;
            listener = null;
            if (timer != null && plugin) plugin.StopCoroutine(timer);
            timer = null;
            request?.Dispose();
            request = null;
            if (Source)
            {
                Source.Stop();
                Source.clip = null;
            }
            if (temporary) Object.Destroy(temporary);
            temporary = null;
        }

        internal void Release()
        {
            CollectionPanel.Dismiss();
            SceneManager.activeSceneChanged -= OnSceneChanged;
            Stop();
            entries = null;
            previewVolume = null;
            choices.Clear();
            current = null;
            if (Source) Object.Destroy(Source);
            Source = null;
        }
    }
}
