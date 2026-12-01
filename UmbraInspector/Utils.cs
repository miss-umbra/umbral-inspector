using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Lumina.Excel.Sheets;
using UmbraInspector.Properties;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Reflection;

namespace UmbraInspector
{
    public static class Utils
    {
        public static void DrawHelp(bool AtTheEnd, string helpMessage)
        {
            if (AtTheEnd)
            {
                ImGui.SameLine();
                ImGui.TextColored(ImGuiColors.DalamudGrey, "(?)");
                SetHoverTooltip(helpMessage);
            }
            else
            {
                ImGui.TextColored(ImGuiColors.DalamudGrey, "(?)");
                SetHoverTooltip(helpMessage);
                ImGui.SameLine();
            }
        }

        public static string GetWorldName(uint worldId)
        {
            var world = Plugin.DataManager.GetExcelSheet<World>().GetRowOrDefault(worldId);
            if (world != null)
            {
                return world.Value.Name.ToString();
            }
            return "Unknown";
        }

        public static World? GetWorld(uint worldId)
        {
            var worldSheet = Plugin.DataManager.GetExcelSheet<World>();
            if (worldSheet.TryGetRow(worldId, out var world))
            {
                return world;
            }
            return null;
        }

        public static string GetRegionCode(World? world)
        {
            if (world == null)
                return string.Empty;

            return world.Value.DataCenter.ValueNullable?.Region.RowId switch
            {
                1 => "JP",
                2 => "NA",
                3 => "EU",
                4 => "OC",
                _ => string.Empty,
            };
        }

        public static string GetRegionLongName(World? world)
        {
            if (world == null)
                return string.Empty;

            return world.Value.DataCenter.ValueNullable?.Region.RowId switch
            {
                1 => Loc.UtilsJP,
                2 => Loc.UtilsNA,
                3 => Loc.UtilsEU,
                4 => Loc.UtilsOCE,
                _ => string.Empty,
            };
        }

        public static bool IsWorldValid(uint worldId)
        {
            var world = GetWorld(worldId);
            return IsWorldValid(world);
        }

        public static bool IsWorldValid(World? world)
        {
            if (world == null || world.Value.Name.IsEmpty)
                return false;

            var regionCode = GetRegionCode(world);
            if (string.IsNullOrEmpty(regionCode))
                return false;

            return char.IsUpper(world.Value.Name.ToString()[0]);
        }

        public static void TextCopy(Vector4 col, string text)
        {
            ImGui.TextColored(col, text);
            if (ImGui.IsItemHovered())
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            }
            if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
            {
                ImGui.SetClipboardText(text);
            }
        }

        public static void TextWrapped(string s)
        {
            ImGui.PushTextWrapPos();
            ImGui.TextUnformatted(s);
            ImGui.PopTextWrapPos();
        }

        public static void TextWrapped(Vector4? col, string s)
        {
            ImGui.PushTextWrapPos(0);
            Text(col, s);
            ImGui.PopTextWrapPos();
        }

        public static void OpenFolder(string path)
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }

        public static void ColoredTextWrapped(Vector4? textColor, string s)
        {
            if (!string.IsNullOrWhiteSpace(s))
            {
                ImGui.PushTextWrapPos(0);
                Text(textColor, s);
                ImGui.PopTextWrapPos();
            }
        }

        public static void Text(Vector4? col, string s)
        {
            if (col.HasValue)
                ImGui.PushStyleColor(ImGuiCol.Text, col.Value);
            ImGui.TextUnformatted(s);
            if (col.HasValue)
                ImGui.PopStyleColor();
        }

        public static void SetHoverTooltip(string tooltip)
        {
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                ImGui.BeginTooltip();
                ImGui.TextUnformatted(tooltip);
                ImGui.EndTooltip();
            }
        }

        public static void IconText(Vector4 textColor, FontAwesomeIcon icon)
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            using (ImRaii.PushColor(ImGuiCol.Text, textColor))
            {
                ImGui.TextUnformatted(icon.ToIconString());
            }
        }

        public static string clientVer => Assembly.GetExecutingAssembly().GetName().Version!.ToString();

        public static string Vector3ToString(Vector3 v)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:0.00},{1:0.00},{2:0.00}", v.X, v.Y, v.Z);
        }

        public static Vector3 Vector3FromString(string s)
        {
            string[] parts = s.Contains(',')
                ? s.Split(',')
                : s.Split('.');

            if (parts.Length >= 3
                && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float y)
                && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
            {
                return new Vector3(x, y, z);
            }

            return Vector3.Zero;
        }

        public static void AddNotification(string content, NotificationType type, bool minimized = true, System.Action? onClick = null)
        {
            GUI.ToastPill.Show(content, onClick);
        }

        public static string BytesToString(long byteCount)
        {
            string[] suf = { "B", "KB", "MB", "GB", "TB", "PB", "EB" };
            if (byteCount == 0)
                return "0 " + suf[0];

            var bytes = Math.Abs(byteCount);
            var place = Convert.ToInt32(Math.Floor(Math.Log(bytes, 1024)));
            var num = Math.Round(bytes / Math.Pow(1024, place), 2);
            return (Math.Sign(byteCount) * num).ToString("N2") + " " + suf[place];
        }

        public static bool CtrlShiftButton(FontAwesomeIcon icon, string label, string tooltip = "")
        {
            var ctrlShiftHeld = ImGui.GetIO() is { KeyCtrl: true, KeyShift: true };

            bool ret;
            using (ImRaii.Disabled(!ctrlShiftHeld))
                ret = ImGuiComponents.IconButtonWithText(icon, label) && ctrlShiftHeld;

            if (!string.IsNullOrEmpty(tooltip) && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(tooltip);

            return ret;
        }

        public static void SetupTableColumns(string[] columns)
        {
            foreach (var column in columns)
            {
                ImGui.TableSetupColumn(column, ImGuiTableColumnFlags.WidthFixed);
            }
            ImGui.TableHeadersRow();
        }

        public static void DisplayWorldInfo(uint? worldId, bool helpText = true)
        {
            if (!worldId.HasValue || worldId.Value == 0)
            {
                ImGui.Text("---");
                return;
            }

            var world = GetWorld(worldId.Value);
            if (world != null)
            {
                if (helpText)
                {
                    DrawHelp(false, $"{Loc.UtilRegion}: {GetRegionCode(world.Value)}\n{Loc.UtilDataCenter}: {world.Value.DataCenter.Value.Name}\n{Loc.MnWorld}: {world.Value.Name}");
                }

                ImGui.Text(world.Value.Name.ExtractText());
            }
            else
            {
                ImGui.Text("---");
            }
        }

        public static void CopyButton(string? clipboardText, string buttonId)
        {
            if (string.IsNullOrEmpty(clipboardText))
                return;

            if (ImGui.IsKeyDown(ImGuiKey.LeftCtrl))
            {
                if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Copy, $"##{buttonId}", new Vector2(23, 22)))
                {
                    ImGui.SetClipboardText(clipboardText);
                }
                SetHoverTooltip(Loc.UtilsCopyText);
                ImGui.SameLine();
            }
        }

        public static void IconWithTooltip(FontAwesomeIcon icon, string tooltipText)
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.DalamudWhite))
            {
                ImGui.TextUnformatted($"{icon.ToIconString()}");
                using (ImRaii.PushFont(UiBuilder.DefaultFont))
                {
                    SetHoverTooltip(tooltipText);
                }
            }
            ImGui.SameLine();
        }

        private static readonly ConcurrentDictionary<ushort, bool> OpenWorldTerritoryCache = new();

        /// <summary>
        /// Returns true only for non-instanced open maps (towns, overworld zones, housing wards/interiors,
        /// Gold Saucer, Chocobo Square, FC garrison) where Free Company tags are reliably visible.
        /// Instanced maps (duties, trials, raids, field ops, PvP, etc.) return false.
        /// </summary>
        public static bool IsOpenWorldTerritory(ushort? territoryId)
        {
            if (!territoryId.HasValue || territoryId.Value == 0)
                return false;

            return OpenWorldTerritoryCache.GetOrAdd(territoryId.Value, static tid =>
            {
                var territory = Plugin.DataManager.GetExcelSheet<TerritoryType>()?.GetRowOrDefault(tid);
                if (territory == null)
                    return false;

                return territory.Value.TerritoryIntendedUse.RowId is 0 or 1 or 13 or 14 or 19 or 23 or 30;
            });
        }

        /// <summary>
        /// Determines whether an empty FC tag ("no FC") should be trusted for FC change tracking.
        /// Returns false on instanced maps (duties, raids, trials, field ops, etc.) or when the player
        /// is visiting another world (Wanderer/Traveler), where FFXIV hides FC tags.
        /// </summary>
        public static bool ShouldTrustEmptyFcTag(ushort? territoryId, ushort? homeWorldId, ushort? currentWorldId)
        {
            if (!IsOpenWorldTerritory(territoryId))
                return false;

            if (homeWorldId is > 0 and < 65535 && currentWorldId is > 0 and < 65535 && homeWorldId.Value != currentWorldId.Value)
                return false;

            return true;
        }

        private static readonly ConcurrentDictionary<uint, Vector4?> UiColorCache = new();

        /// <summary>
        /// Resolves a Lumina UIColor RowId (used by FFXIV and PlayerTrack) to an ImGui RGBA Vector4
        /// using Dalamud's UIForegroundPayload for exact channel order.
        /// </summary>
        public static Vector4 GetUiColor(uint uiColorId, Vector4 fallback)
        {
            if (uiColorId == 0 || uiColorId > ushort.MaxValue)
                return fallback;

            var cached = UiColorCache.GetOrAdd(uiColorId, static id =>
            {
                try
                {
                    var payload = new UIForegroundPayload((ushort)id);
                    uint abgr = payload.ABGR;
                    if (abgr == 0)
                        return null;

                    var vec = ImGui.ColorConvertU32ToFloat4(abgr);
                    if (vec.W <= 0.01f)
                        vec.W = 1.0f;
                    return vec;
                }
                catch
                {
                    return null;
                }
            });

            return cached ?? fallback;
        }

        public static void DrawIconGlyph(string? glyph, Vector4 color)
        {
            if (string.IsNullOrEmpty(glyph))
                return;

            using (ImRaii.PushFont(UiBuilder.IconFont))
            using (ImRaii.PushColor(ImGuiCol.Text, color))
            {
                ImGui.TextUnformatted(glyph);
            }
        }

        public static ISharedImmediateTexture GetIcon(uint iconID)
            => Plugin.TextureProvider.GetFromGameIcon(new GameIconLookup(iconID, false, true));
    }
}
