using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.UI;
using System;
using System.Collections.Generic;
using System.Linq;

namespace RoomFinishNumerator
{
    public static class CitrusFinishAdapter
    {
        public static string Describe() => @"{""tool"":""RoomFinishNumerator"",""ids"":""Placed rooms in the active host document."",""linkInstanceId"":""Unsupported."",""options"":{""type"":""object"",""properties"":{""byLevel"":{""type"":""boolean"",""default"":false},""considerCeilings"":{""type"":""boolean"",""default"":false},""includeBaseboards"":{""type"":""boolean"",""default"":false},""openings"":{""type"":""string"",""enum"":[""keep"",""calculate"",""reset""],""default"":""keep"",""description"":""Calculate the total door, window and curtain-wall opening area for selected rooms or explicitly reset the area.""},""phaseFilterId"":{""type"":""integer"",""minimum"":1,""description"":""Optional host phase filter for openings=calculate. Uses the selected room phase.""},""initializeBottomHeight"":{""type"":""boolean"",""default"":false,""description"":""Set an uninitialized bottom finish height to zero; preserve existing nonzero heights.""}},""required"":[],""additionalProperties"":false},""units"":""Revit element IDs; no user-supplied measurements."",""limits"":""Lists are computed within the selected rooms. Groups use wall, bottom wall and optionally ceiling finishes. Heights and opening areas require existing instance parameters with length and area dimensions, respectively. Select rooms from one phase. byLevel separates groups by host target level.""}";

        public static string Run(UIApplication app, string requestJson)
        {
            return Run(app, requestJson, null);
        }

        public static string Run(UIApplication app, string requestJson, Action beforeCommit)
        {
            var host = app?.ActiveUIDocument?.Document;
            if (host == null || host.IsFamilyDocument || host.IsReadOnly)
                throw new InvalidOperationException("Откройте проект Revit, доступный для записи.");
            var scope = FinishScope.Parse(requestJson, "byLevel", "considerCeilings", "includeBaseboards", "openings", "phaseFilterId", "initializeBottomHeight");
            var writes = new FinishWrites();
            if (scope.LinkId.HasValue) throw new ArgumentException("Для записи требуются помещения текущего файла.");
            var rooms = FinishWrites.Read<Room>(host, scope.Ids);
            var command = new RoomFinishNumeratorCommand();
            var filter = scope.PhaseFilterId.HasValue ? host.GetElement(FinishWrites.Id(scope.PhaseFilterId.Value)) as PhaseFilter : null;
            if (scope.PhaseFilterId.HasValue && filter == null) throw new ArgumentException("Указанный фильтр стадий отсутствует.");
            foreach (var room in rooms)
            {
                FinishWrites.Named(room, "АР_ОтделкаСтенСнизу");
                if (scope.Flag("initializeBottomHeight"))
                {
                    var height = FinishWrites.Named(room, "АР_ВысотаОтделкиСтенСнизу");
                    if (height.StorageType != StorageType.Double) throw new ArgumentException("Высота нижней отделки должна быть длиной.");
                    if (!height.HasValue || height.AsDouble() == 0)
                        writes.AddNumber(room, height, 0.0, false);
                }
                if (scope.Openings != "keep")
                {
                    var parameter = room.get_Parameter(new Guid("18e3f49d-1315-415f-8359-8f045a7a8938"));
                    double area = scope.Openings == "reset" ? 0.0 : command.CalculateSelectedRoomOpeningArea(room, filter);
                    writes.AddNumber(room, parameter, area, true);
                }
            }
            var natural = new AlphanumComparatorFastString();
            var candidates = rooms.OrderBy(r => r.Number, natural).ToList();
            foreach (var group in candidates.GroupBy(r =>
            {
                var properties = RoomFinishNumeratorCommand.ReadFinishProperties(r, scope.Flag("considerCeilings"));
                return new { Level = scope.Flag("byLevel") ? r.LevelId : null,
                    properties.WallFinishStrParam, properties.BottomWallFinishStrParam, properties.CeilingFinishStrParam };
            }))
            {
                string numbers = string.Join(", ", group.Select(r => r.Number));
                string names = string.Join(", ", group.Select(r => r.get_Parameter(BuiltInParameter.ROOM_NAME).AsString()).Distinct());
                foreach (var room in group)
                {
                    writes.Add(room, FinishWrites.Named(room, "АР_НомераПомещенийВедОтделки"), numbers);
                    writes.Add(room, FinishWrites.Named(room, "АР_ИменаПомещенийВедОтделки"), names);
                }
            }
            if (scope.Flag("includeBaseboards"))
            {
                foreach (var group in candidates.GroupBy(r => new {
                    Level = scope.Flag("byLevel") ? r.LevelId : null,
                    Finish = r.get_Parameter(BuiltInParameter.ROOM_FINISH_BASE).AsString() }))
                {
                    string numbers = string.Join(", ", group.Select(r => r.Number));
                    foreach (var room in group)
                        writes.Add(room, FinishWrites.Named(room, "АР_НомераПомещенийВедПлинтусов"), numbers);
                }
            }
            return writes.Apply(host, beforeCommit);
        }
    }
}
