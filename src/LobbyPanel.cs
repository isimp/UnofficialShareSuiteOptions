using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using BepInEx.Configuration;

namespace ShareSuiteSettings
{
    /// <summary>One row of the lobby panel: a setting, the name shown for it and its tooltip.</summary>
    internal readonly struct LobbyRow
    {
        public ConfigEntryBase Entry { get; }
        public string Name { get; }
        public string Tooltip { get; }

        public LobbyRow(ConfigEntryBase entry, string name, string tooltip)
        {
            Entry = entry;
            Name = name;
            Tooltip = tooltip;
        }
    }

    /// <summary>
    /// InLobbyConfig's lobby panel, when InLobbyConfig is installed. It is reached by reflection: it
    /// publishes no license, so no copy of it can be compiled against, and this mod has to run
    /// without it. Only its public API is used: ModConfigEntry, ModConfigCatalog and the constructors
    /// of its field types.
    /// </summary>
    internal sealed class LobbyPanel
    {
        private const string Root = "InLobbyConfig.";
        private const string Fields = "InLobbyConfig.Fields.";

        private readonly Assembly assembly;

        private LobbyPanel(Assembly assembly)
        {
            this.assembly = assembly;
        }

        /// <returns>Null when InLobbyConfig isn't loaded.</returns>
        public static LobbyPanel Find()
        {
            if (!Chainloader.PluginInfos.TryGetValue(ShareSuiteRows.InLobbyConfigGuid, out var info) || info.Instance == null) return null;
            return new LobbyPanel(info.Instance.GetType().Assembly);
        }

        /// <summary>The names InLobbyConfig lists so far.</summary>
        public List<string> ListedNames()
        {
            var entryType = Type(Root + "ModConfigEntry");
            var list = (IEnumerable)Type(Root + "ModConfigCatalog")
                .GetProperty("ReadonlyList", BindingFlags.Public | BindingFlags.Static).GetValue(null);
            var name = entryType.GetProperty("DisplayName");
            return list.Cast<object>().Select(e => name.GetValue(e) as string).ToList();
        }

        /// <summary>Lists the sections under one name, in the given order.</summary>
        /// <returns>Rows of a type the panel has no field for; they are left out.</returns>
        public List<LobbyRow> Add(string displayName, IEnumerable<KeyValuePair<string, List<LobbyRow>>> sections)
        {
            var entryType = Type(Root + "ModConfigEntry");
            var fieldType = Type(Fields + "IConfigField");
            var entry = Activator.CreateInstance(entryType);
            entryType.GetProperty("DisplayName").SetValue(entry, displayName);
            var sectionFields = (IDictionary)entryType.GetProperty("SectionFields").GetValue(entry);

            var skipped = new List<LobbyRow>();
            foreach (var section in sections)
            {
                var fields = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(fieldType));
                foreach (var row in section.Value)
                {
                    var field = Field(row);
                    if (field == null) skipped.Add(row);
                    else fields.Add(field);
                }
                if (fields.Count > 0) sectionFields[section.Key] = fields;
            }

            Type(Root + "ModConfigCatalog").GetMethod("Add", BindingFlags.Public | BindingFlags.Static).Invoke(null, new[] { entry });
            return skipped;
        }

        // The field types' constructors taking a name and a tooltip text; optional parameters are
        // passed as null, as InLobbyConfig's own helper for BepInEx entries does.
        private object Field(LobbyRow row)
        {
            switch (row.Entry)
            {
                case ConfigEntry<bool> toggle:
                    return New("BooleanConfigField", new[] { typeof(string), typeof(string), typeof(Func<bool>), typeof(Action<bool>) },
                        row.Name, row.Tooltip, (Func<bool>)(() => toggle.Value), (Action<bool>)(v => toggle.Value = v));
                case ConfigEntry<int> number:
                    return New("IntConfigField", new[] { typeof(string), typeof(string), typeof(Func<int>), typeof(Action<int>), typeof(Action<int>), typeof(int?), typeof(int?) },
                        row.Name, row.Tooltip, (Func<int>)(() => number.Value), null, (Action<int>)(v => number.Value = v), null, null);
                case ConfigEntry<float> single:
                    return New("FloatConfigField", new[] { typeof(string), typeof(string), typeof(Func<float>), typeof(Action<float>), typeof(Action<float>), typeof(float?), typeof(float?) },
                        row.Name, row.Tooltip, (Func<float>)(() => single.Value), null, (Action<float>)(v => single.Value = v), null, null);
                case ConfigEntry<string> text:
                    return New("StringConfigField", new[] { typeof(string), typeof(string), typeof(Func<string>), typeof(Action<string>), typeof(Action<string>) },
                        row.Name, row.Tooltip, (Func<string>)(() => text.Value), null, (Action<string>)(v => text.Value = v));
            }
            var entry = row.Entry;
            if (entry.SettingType.IsEnum)
            {
                return New("EnumConfigField", new[] { typeof(Type), typeof(string), typeof(string), typeof(Func<Enum>), typeof(Action<Enum>) },
                    entry.SettingType, row.Name, row.Tooltip, (Func<Enum>)(() => (Enum)entry.BoxedValue), (Action<Enum>)(v => entry.BoxedValue = v));
            }
            return null;
        }

        private object New(string typeName, Type[] parameters, params object[] arguments)
        {
            var constructor = Type(Fields + typeName).GetConstructor(parameters)
                              ?? throw new MissingMethodException(Fields + typeName, ".ctor");
            return constructor.Invoke(arguments);
        }

        private Type Type(string name)
            => assembly.GetType(name) ?? throw new TypeLoadException("InLobbyConfig has no type " + name);
    }
}
