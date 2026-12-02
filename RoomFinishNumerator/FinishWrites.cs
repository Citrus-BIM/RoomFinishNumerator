using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace RoomFinishNumerator
{
    internal sealed class FinishWrites
    {
        private sealed class Value
        {
            public Parameter Parameter;
            public Element Owner;
            public string Original;
            public string Text;
            public double? NumericValue;
        }

        private readonly List<Value> values = new List<Value>();
        internal static readonly Guid RoomBookNumber = new Guid("22868552-0e64-49b2-b8d9-9a2534bf0e14");
        internal static readonly Guid RoomBookName = new Guid("b59a22a9-7890-45bd-9f93-a186341eef58");

        internal static ElementId Id(long value)
        {
            var id = ElementIdCompat.Create(value);
            if (ElementIdCompat.GetValue(id) != value)
                throw new ArgumentException("Идентификатор выходит за диапазон этой версии Revit.");
            return id;
        }

        internal static List<T> Read<T>(Document doc, long[] ids) where T : Element
        {
            if (ids == null) throw new ArgumentException("Явно укажите options.roomIds.");
            var elements = new List<T>(ids.Length);
            foreach (var value in ids)
            {
                var element = doc.GetElement(Id(value)) as T;
                if (element == null || (element is Room room && room.Area <= 0))
                    throw new ArgumentException("Элемент " + value + " отсутствует, имеет другой класс или является неразмещённым помещением.");
                elements.Add(element);
            }
            if (typeof(T) == typeof(Room) && elements.Cast<Room>().Select(
                    r => r.get_Parameter(BuiltInParameter.ROOM_PHASE_ID)?.AsElementId()).Distinct().Count() > 1)
                throw new ArgumentException("Укажите помещения одной стадии.");
            return elements;
        }

        internal static Document RoomSource(Document host, long? linkId, out Transform transform)
        {
            transform = Transform.Identity;
            if (!linkId.HasValue) return host;
            var link = host.GetElement(Id(linkId.Value)) as RevitLinkInstance;
            var linked = link?.GetLinkDocument();
            if (linked == null) throw new ArgumentException("Указанная связь отсутствует или выгружена.");
            transform = link.GetTotalTransform();
            return linked;
        }

        internal static Parameter Named(Element owner, string name)
        {
            var found = owner.GetParameters(name);
            if (found.Count != 1)
                throw new InvalidOperationException("Параметр отсутствует или неоднозначен: " + name + ", элемент " + owner.Id);
            return found[0];
        }

        internal void Add(Element owner, Parameter parameter, string text)
        {
            if (parameter == null || parameter.StorageType != StorageType.String ||
                !parameter.Element.Id.Equals(owner.Id) || !Equals(parameter.Element.Document, owner.Document))
                throw new InvalidOperationException("Требуется текстовый параметр экземпляра " + owner.Id);
            text = text ?? string.Empty;
            string original = parameter.AsString() ?? string.Empty;
            if (original != text && parameter.IsReadOnly)
                throw new InvalidOperationException("Параметр недоступен для записи: " + parameter.Definition.Name + ", элемент " + owner.Id);
            values.Add(new Value { Parameter = parameter, Owner = owner, Original = original, Text = text });
        }

        internal void AddNumber(Room room, Parameter parameter, double value, bool area)
        {
            if (parameter == null || parameter.StorageType != StorageType.Double ||
                !parameter.Element.Id.Equals(room.Id) || !Equals(parameter.Element.Document, room.Document))
                throw new ArgumentException("Требуется числовой параметр экземпляра помещения " + room.Id);
#if R2019 || R2020 || R2021
            bool compatible = parameter.Definition.ParameterType == (area ? ParameterType.Area : ParameterType.Length);
#else
            bool compatible = parameter.Definition.GetDataType().Equals(area ? SpecTypeId.Area : SpecTypeId.Length);
#endif
            if (!compatible || double.IsNaN(value) || double.IsInfinity(value) || value < 0)
                throw new ArgumentException("Несовместимые единицы или недопустимое значение: " + parameter.Definition.Name);
            var original = parameter.HasValue ? parameter.AsDouble().ToString("R", CultureInfo.InvariantCulture) : "<unset>";
            var desired = value.ToString("R", CultureInfo.InvariantCulture);
            if (original != desired && parameter.IsReadOnly)
                throw new InvalidOperationException("Параметр недоступен для записи: " + parameter.Definition.Name);
            values.Add(new Value { Owner = room, Parameter = parameter, Original = original, Text = desired, NumericValue = value });
        }

        internal string Apply(Document document, Action beforeCommit)
        {
            var changed = values.Where(v => v.Original != v.Text).ToList();
            foreach (var write in changed)
            {
                if (write.Owner.GroupId != ElementId.InvalidElementId &&
                    !(write.Parameter.Definition is InternalDefinition definition && definition.VariesAcrossGroups))
                    throw new InvalidOperationException("Параметр «" + write.Parameter.Definition.Name +
                        "» должен сохранять общее значение для экземпляров группы. Запись у элемента " + write.Owner.Id +
                        " может затронуть элементы вне выбранного набора.");
            }
            var affected = changed.Select(v => ElementIdCompat.GetValue(v.Owner.Id).Value).Distinct().OrderBy(id => id).ToArray();
            string fingerprint;
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
            using (var sha = SHA256.Create())
            {
                foreach (var v in values.OrderBy(v => v.Owner.UniqueId, StringComparer.Ordinal)
                                        .ThenBy(v => ElementIdCompat.GetValue(v.Parameter.Id)))
                {
                    writer.Write(v.Owner.UniqueId);
                    writer.Write(ElementIdCompat.GetValue(v.Parameter.Id).Value);
                    writer.Write(v.Original);
                    writer.Write(v.Text);
                }
                writer.Flush();
                fingerprint = BitConverter.ToString(sha.ComputeHash(stream.ToArray())).Replace("-", "");
            }
            if (affected.Length > 0)
            {
                using (var tx = new Transaction(document, "Нумерация отделки"))
                {
                    if (tx.Start() != TransactionStatus.Started)
                        throw new InvalidOperationException("Не удалось открыть транзакцию нумерации.");
                    var failures = tx.GetFailureHandlingOptions();
                    failures.SetFailuresPreprocessor(new FinishFailures());
                    failures.SetClearAfterRollback(true);
                    tx.SetFailureHandlingOptions(failures);
                    foreach (var v in changed)
                        if (!(v.NumericValue.HasValue ? v.Parameter.Set(v.NumericValue.Value) : v.Parameter.Set(v.Text)))
                            throw new InvalidOperationException("Не удалось заполнить " + v.Parameter.Definition.Name + " у элемента " + v.Owner.Id);
                    beforeCommit?.Invoke();
                    if (tx.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit откатил изменения параметров отделки.");
                }
            }
            return "{\"affected\":" + affected.Length.ToString(CultureInfo.InvariantCulture) +
                ",\"message\":\"Нумерация отделки выполнена.\",\"fingerprint\":\"" + fingerprint +
                "\",\"changedIds\":[" + string.Join(",", affected.Select(id => id.ToString(CultureInfo.InvariantCulture))) + "]}";
        }

        private sealed class FinishFailures : IFailuresPreprocessor
        {
            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                return accessor.GetFailureMessages().Count > 0 ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
            }
        }
    }
}
