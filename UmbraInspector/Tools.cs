using Lumina.Excel.Sheets;
using UmbraInspector.Properties;
using System;

namespace UmbraInspector
{
    public static class Tools
    {
        public static long UnixTime => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        public static string ToTimeSinceString(long unixTime)
        {
            if (unixTime <= 0)
                return "---";

            var value = DateTimeOffset.FromUnixTimeSeconds(unixTime).ToLocalTime().DateTime;
            TimeSpan ts = DateTime.Now.Subtract(value);

            if (ts.Days > 0)
                return string.Format(Loc.ToolsTimeSinceAgo, ts.Days, (ts.Days > 1) ? Loc.ToolsDays : Loc.ToolsDay);
            if (ts.Hours > 0)
                return string.Format(Loc.ToolsTimeSinceMinutesAgo, ts.Hours, (ts.Hours > 1) ? Loc.ToolsHours : Loc.ToolsHour, ts.Minutes);
            if (ts.Minutes > 0)
                return string.Format(Loc.ToolsTimeSinceSecondsAgo, ts.Minutes, (ts.Minutes > 1) ? Loc.ToolsMinutes : Loc.ToolsMinute, ts.Seconds);
            if (ts.Seconds > 0)
                return string.Format(Loc.ToolsTimeSinceAgo, ts.Seconds, (ts.Seconds > 1) ? Loc.ToolsSeconds : Loc.ToolsSecond);
            return Loc.ToolsJustNow;
        }

        public static string UnixTimeConverter(long unixTime)
        {
            if (unixTime <= 0)
                return "---";

            return DateTimeOffset.FromUnixTimeSeconds(unixTime).ToLocalTime().DateTime.ToString();
        }

        public static TerritoryType? GetTerritory(ushort territoryId) => new ExcelResolver<TerritoryType>(territoryId).GameData;

        public static string GetTerritoryName(ushort territoryId) =>
            new ExcelResolver<TerritoryType>(territoryId).GameData is { PlaceName.Value.Name: var name, PlaceNameRegion.Value.Name: var region }
            ? $"{name}, {region}" : "[Unknown]";
    }
}
