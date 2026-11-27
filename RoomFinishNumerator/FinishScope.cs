using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace RoomFinishNumerator
{
    internal sealed class FinishScope
    {
        internal long[] Ids { get; private set; }
        internal long? LinkId { get; private set; }
        internal long[] RoomIds { get; private set; }
        internal string Openings { get; private set; } = "keep";
        internal long? PhaseFilterId { get; private set; }
        private readonly HashSet<string> flags = new HashSet<string>(StringComparer.Ordinal);

        internal bool Flag(string name) => flags.Contains(name);

        internal static FinishScope Parse(string json, params string[] allowedOptions)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > 65536)
                throw new ArgumentException("Требуется ограниченный JSON-запрос с ids.");
            XElement root;
            try
            {
                using (var reader = JsonReaderWriterFactory.CreateJsonReader(
                    Encoding.UTF8.GetBytes(json), new XmlDictionaryReaderQuotas()))
                    root = XDocument.Load(reader).Root;
            }
            catch (XmlException)
            {
                throw new ArgumentException("Некорректный JSON запроса.");
            }
            var fields = Fields(root, "ids", "linkInstanceId", "options");
            if (!fields.TryGetValue("ids", out var ids))
                throw new ArgumentException("Укажите ids.");
            var result = new FinishScope { Ids = ReadIds(ids) };
            if (fields.TryGetValue("linkInstanceId", out var link) && (string)link.Attribute("type") != "null")
                result.LinkId = ReadId(link);
            if (!fields.TryGetValue("options", out var options))
                return result;

            foreach (var option in Fields(options, allowedOptions))
            {
                if (option.Key == "roomIds")
                    result.RoomIds = ReadIds(option.Value);
                else if (option.Key == "openings")
                {
                    if ((string)option.Value.Attribute("type") != "string" ||
                        !new[] { "keep", "calculate", "reset" }.Contains(option.Value.Value))
                        throw new ArgumentException("Для openings укажите keep, calculate или reset.");
                    result.Openings = option.Value.Value;
                }
                else if (option.Key == "phaseFilterId")
                    result.PhaseFilterId = ReadId(option.Value);
                else
                {
                    if ((string)option.Value.Attribute("type") != "boolean")
                        throw new ArgumentException("Требуется логическое значение для " + option.Key);
                    if (option.Value.Value == "true") result.flags.Add(option.Key);
                }
            }
            if (result.PhaseFilterId.HasValue && result.Openings != "calculate")
                throw new ArgumentException("phaseFilterId применяется только для openings=calculate.");
            return result;
        }

        private static Dictionary<string, XElement> Fields(XElement node, params string[] allowed)
        {
            if ((string)node?.Attribute("type") != "object")
                throw new ArgumentException("Ожидался JSON-объект.");
            var fields = new Dictionary<string, XElement>(StringComparer.Ordinal);
            foreach (var field in node.Elements())
            {
                string key = field.Name.LocalName;
                if (!allowed.Contains(key) || fields.ContainsKey(key))
                    throw new ArgumentException("Неизвестное или повторное поле: " + key);
                fields.Add(key, field);
            }
            return fields;
        }

        private static long[] ReadIds(XElement array)
        {
            var ids = array.Elements().Select(ReadId).OrderBy(id => id).ToArray();
            if ((string)array.Attribute("type") != "array" || ids.Length == 0 || ids.Length > 500 || ids.Distinct().Count() != ids.Length)
                throw new ArgumentException("Требуется от 1 до 500 уникальных положительных идентификаторов.");
            return ids;
        }

        private static long ReadId(XElement node)
        {
            if ((string)node.Attribute("type") != "number" ||
                !long.TryParse(node.Value, NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id <= 0)
                throw new ArgumentException("Ожидался положительный целочисленный идентификатор Revit.");
            return id;
        }
    }
}
