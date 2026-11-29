using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Serialization;

namespace Bente24.Shared.Util
{
    /// <summary>Einheitliche JSON-Einstellungen für Server, Agent, Konsole (camelCase, Enums als Strings, UTC).</summary>
    public static class Json
    {
        public static readonly JsonSerializerSettings Settings = CreateSettings(Formatting.None);
        public static readonly JsonSerializerSettings IndentedSettings = CreateSettings(Formatting.Indented);

        private static JsonSerializerSettings CreateSettings(Formatting formatting)
        {
            var s = new JsonSerializerSettings
            {
                ContractResolver = new CamelCasePropertyNamesContractResolver(),
                DateTimeZoneHandling = DateTimeZoneHandling.Utc,
                NullValueHandling = NullValueHandling.Include,
                Formatting = formatting,
                MissingMemberHandling = MissingMemberHandling.Ignore
            };
            s.Converters.Add(new StringEnumConverter());
            return s;
        }

        public static string Serialize(object value, bool indented = false)
        {
            return JsonConvert.SerializeObject(value, indented ? IndentedSettings : Settings);
        }

        public static T Deserialize<T>(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return default(T);
            return JsonConvert.DeserializeObject<T>(json, Settings);
        }

        /// <summary>Tiefe Kopie über JSON-Roundtrip.</summary>
        public static T Clone<T>(T value)
        {
            if (value == null) return default(T);
            return Deserialize<T>(Serialize(value));
        }
    }
}
