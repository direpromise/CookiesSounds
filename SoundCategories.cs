using System;
using System.Collections.Generic;
using BepInEx.Configuration;

namespace CookiesSounds
{
    // Resolve once when indexing each folder. The audio hooks only read the bound switch.
    internal sealed class SoundCategories
    {
        private readonly Dictionary<string, ConfigEntry<bool>> switches =
            new Dictionary<string, ConfigEntry<bool>>(StringComparer.Ordinal);

        internal SoundCategories(ConfigFile config, List<ConfigEntryBase> controls)
        {
            void Add(string label, string text, params string[] names)
            {
                var toggle = config.Bind("Categories", label, true, text);
                controls.Add(toggle);
                foreach (var name in names)
                    switches.Add(name, toggle);
            }

            Add("Gift openings", "Custom opening sounds for ordinary and golden gifts.", "OpenBox");
            Add("Scanner", "Use your own scanner pings from the ogg folder. Without clips, you hear the original ping.", "Scan");
            Add("Item drops", "Sounds made when dropping scrap and tools.", "Drop");
            Add("Creatures and traps", "Enemy calls, attacks, turrets and traps.",
                "Found1", "Frighten1", "Frighten3", "growl", "PhoneScream", "PuffSFX", "Roar",
                "SpiderAttack", "SpiderDie", "SpringWobble1", "Stomp1", "TurretActivate", "TurretSeePlayer");
            Add("Player and voice", "Breathing, injury, helmet, voice and microphone sounds.",
                "Breathing", "CriticalInjuryWithCrack", "DieFromFallDamageSFX1", "ExplodeHead",
                "ReleaseHelmetGas", "ReleaseHelmetGas2", "VoiceCry", "VoiceCry2", "Mic");
            Add("Ship and terminal", "Terminal, purchases, company speech, bells and hangar doors.",
                "BellDinger", "EnterTerminal", "HangarDoorOpening", "IntroCompanySpeech", "PurchaseSFX");
            Add("Alerts and quota", "HUD notifications, quota, time of day and deadline sounds.",
                "AlertHUD", "DaysLeftSFX", "DeadlineAlarm", "FinalDayBeforeDeadline",
                "GlobalNotificationSFX", "LevelUp", "MidDay", "NewProfitQuota", "ReachedQuotaSFX");
            Add("Toys and tools", "Horn, toys, tools, metal doors and other effects.", "Other");
            Add("Dropship music", "Both nearby and distant deliveries.",
                "IcecreamTruckFar", "IcecreamTruckV2", "IcecreamTruckV2VehicleDeliveryVer",
                "IcecreamTruckV2VehicleDeliveryVerFar");
            Add("Background music", "Ambient tracks, room music and the record player.",
                "AmbientMusic1", "AmbientMusic2", "AmbientMusic3", "BellChimeAmbience",
                "CompanyBuildingMusic1", "DangerousMoodAmbience", "LowAction", "RecordPlayerJazz", "ShipAmbiance1");
            Add("Menu music", "Replacement title music on the next play.", "Menu1");
            Add("Apparatus music", "Extra soundtrack when the apparatus is taken.", "Apparatus");
            Add("Departure music", "Extra soundtrack during the ship departure alert.", "Escape");
        }

        internal static bool Personal(string key) =>
            key.StartsWith("Mic", StringComparison.Ordinal) || key == "Breathing" ||
            key == "CriticalInjuryWithCrack" || key == "DieFromFallDamageSFX1" || key == "ExplodeHead" ||
            key == "ReleaseHelmetGas" || key == "ReleaseHelmetGas2" || key == "VoiceCry" || key == "VoiceCry2";

        internal ConfigEntry<bool> For(string key)
        {
            if (key.StartsWith("Drop", StringComparison.Ordinal)) key = "Drop";
            if (key.StartsWith("Mic", StringComparison.Ordinal)) key = "Mic";
            return switches.TryGetValue(key, out var toggle) ? toggle : switches["Other"];
        }
    }
}
