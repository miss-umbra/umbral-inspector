using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using UmbraInspector.Handlers;
using static UmbraInspector.Handlers.PersistenceContext;

namespace UmbraInspector.GUI
{
    public class FreeCompanyDetailsWindow : Window, IDisposable
    {
        private enum FcTab
        {
            CurrentMembers,
            PastMembers,
            NameTagHistory,
            PotentialMembers,
        }

        public string WindowKey { get; }

        private ulong _fcId;
        private string _tag;
        private ushort? _worldId;
        private FcTrackKind _kind;

        private FreeCompanyDetails? _details;
        private volatile bool _isLoading;
        private string _memberFilter = string.Empty;
        private FcTab _activeTab = FcTab.CurrentMembers;

        // Window collapse state (mini card mode, matching DetailsWindow)
        private bool _isCollapsed;
        private Vector2 _expandedSize;
        private bool _restoreExpandedSize;

        internal FreeCompanyDetailsWindow(string windowKey, ulong fcId, string tag, ushort? worldId, FcTrackKind kind)
            : base($"Free Company###UmbraInspectorFc_{windowKey}", ImGuiWindowFlags.NoTitleBar)
        {
            WindowKey = windowKey;
            _fcId = fcId;
            _tag = tag;
            _worldId = worldId;
            _kind = kind;

            ShowCloseButton = false;
            AllowBackgroundBlur = false;
            BgAlpha = 0.90f;
            RespectCloseHotkey = true;
            Size = new Vector2(720, 560);
            SizeCondition = ImGuiCond.FirstUseEver;
            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = new Vector2(460, 380),
                MaximumSize = new Vector2(float.MaxValue, float.MaxValue)
            };

            LoadAsync();
        }

        internal void Reload(ulong fcId, string tag, ushort? worldId, FcTrackKind kind)
        {
            _fcId = fcId;
            _tag = tag;
            _worldId = worldId;
            _kind = kind;
            _memberFilter = string.Empty;
            LoadAsync();
        }

        private void LoadAsync()
        {
            if (_isLoading)
                return;

            _isLoading = true;
            ulong reqId = _fcId;
            string reqTag = _tag;
            ushort? reqWorld = _worldId;
            FcTrackKind reqKind = _kind;

            _ = Task.Run(() =>
            {
                try
                {
                    // Re-resolve if we started with only a tag
                    if (reqId == 0 && !string.IsNullOrEmpty(reqTag))
                    {
                        var resolved = PersistenceContext.ResolveFreeCompanyLookup(null, reqTag, reqWorld);
                        reqId = resolved.FcId;
                        reqTag = resolved.Tag;
                        reqWorld = resolved.WorldId;
                        reqKind = resolved.Kind;
                        _fcId = reqId;
                        _tag = reqTag;
                        _worldId = reqWorld;
                        _kind = reqKind;
                    }

                    var details = PersistenceContext.GetFreeCompanyDetails(reqId, reqTag, reqWorld, reqKind);
                    _details = details;

                    if (details != null)
                    {
                        var fc = details.FreeCompany;
                        string worldName = fc.WorldId.HasValue ? Utils.GetWorldName(fc.WorldId.Value) : string.Empty;
                        LodestoneCrestService.RequestCrest(fc.FreeCompanyId, fc.Name, fc.WorldId, worldName);
                    }
                }
                finally
                {
                    _isLoading = false;
                }
            });
        }

        public override void PreDraw()
        {
            float scale = PlayerPassportComponents.Scale;

            if (_isCollapsed)
            {
                Flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.AlwaysAutoResize;
                SizeConstraints = new WindowSizeConstraints
                {
                    MinimumSize = new Vector2(280f * scale, 54f * scale),
                    MaximumSize = new Vector2(380f * scale, 220f * scale)
                };
            }
            else
            {
                Flags = ImGuiWindowFlags.NoTitleBar;
                SizeConstraints = new WindowSizeConstraints
                {
                    MinimumSize = new Vector2(460, 380),
                    MaximumSize = new Vector2(float.MaxValue, float.MaxValue)
                };

                if (_restoreExpandedSize)
                {
                    _restoreExpandedSize = false;
                    Size = _expandedSize.X >= 460 && _expandedSize.Y >= 380
                        ? _expandedSize
                        : new Vector2(720, 560);
                    SizeCondition = ImGuiCond.Always;
                }
                else if (SizeCondition == ImGuiCond.Always)
                {
                    SizeCondition = ImGuiCond.FirstUseEver;
                }
            }

            ImGui.PushStyleColor(ImGuiCol.WindowBg, PlayerPassportComponents.WindowBg);
            ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0f, 0f, 0f, 0f));
            ImGui.PushStyleColor(ImGuiCol.FrameBg, PlayerPassportComponents.CardBgInner);
            ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, PlayerPassportComponents.CardBgHover);
            ImGui.PushStyleColor(ImGuiCol.FrameBgActive, PlayerPassportComponents.AccentBg);
            ImGui.PushStyleColor(ImGuiCol.Button, PlayerPassportComponents.CardBgHover);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, PlayerPassportComponents.AccentBg);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, PlayerPassportComponents.AccentBgHovered);
            ImGui.PushStyleColor(ImGuiCol.TableHeaderBg, PlayerPassportComponents.CardBgInner);
            ImGui.PushStyleColor(ImGuiCol.TableRowBg, new Vector4(0f, 0f, 0f, 0f));
            ImGui.PushStyleColor(ImGuiCol.TableRowBgAlt, new Vector4(0.14f, 0.115f, 0.22f, 0.30f));
            ImGui.PushStyleColor(ImGuiCol.TableBorderLight, PlayerPassportComponents.SeparatorSubtle);
            ImGui.PushStyleColor(ImGuiCol.TableBorderStrong, PlayerPassportComponents.SeparatorSubtle);
            ImGui.PushStyleColor(ImGuiCol.ScrollbarBg, new Vector4(0.06f, 0.05f, 0.10f, 0.22f));
            ImGui.PushStyleColor(ImGuiCol.ScrollbarGrab, new Vector4(0.32f, 0.26f, 0.50f, 0.60f));
            ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabHovered, new Vector4(0.48f, 0.38f, 0.75f, 0.82f));
            ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabActive, new Vector4(0.66f, 0.52f, 0.94f, 0.95f));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 10f * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 5f * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f * scale, 8f * scale));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(6f * scale, 4f * scale));
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 8f * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, 6f * scale);
        }

        public override void PostDraw()
        {
            ImGui.PopStyleVar(6);
            ImGui.PopStyleColor(17);
        }

        public override void Draw()
        {
            float scale = PlayerPassportComponents.Scale;

            var winPos = ImGui.GetWindowPos();
            var winSize = ImGui.GetWindowSize();
            ImGuiHelpers.PrependBlurBehind(
                ImGui.GetWindowDrawList(),
                winPos,
                winPos + winSize,
                0.03f,
                10f * scale,
                Vector4.Zero,
                Vector4.Zero,
                0f);

            var details = _details;

            if (_isCollapsed && details != null)
            {
                DrawCollapsedMiniCard(details);
                return;
            }

            DrawTopBar(details);

            if (details == null)
            {
                ImGuiHelpers.ScaledDummy(12f);
                using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextMuted))
                    ImGui.TextUnformatted(_isLoading ? "Loading Free Company details..." : "Free Company record not found.");
                return;
            }

            DrawHeroCard(details);
            ImGuiHelpers.ScaledDummy(5f);
            DrawTabStrip(details);
            ImGuiHelpers.ScaledDummy(4f);

            // Ensure active tab is valid for current FC kind
            if (_activeTab == FcTab.PotentialMembers && !(details.Kind == FcTrackKind.Solid && details.HasTagConflict))
                _activeTab = FcTab.CurrentMembers;

            switch (_activeTab)
            {
                case FcTab.CurrentMembers:
                    DrawMembersSection("##FcWinCurrTbl", details.CurrentMembers, showCurrentFc: false);
                    break;
                case FcTab.PastMembers:
                    DrawMembersSection("##FcWinPastTbl", details.PastMembers, showCurrentFc: true);
                    break;
                case FcTab.PotentialMembers:
                    DrawMembersSection("##FcWinPotTbl", details.PotentialMembers, showCurrentFc: true);
                    break;
                case FcTab.NameTagHistory:
                    DrawNameTagHistorySection(details);
                    break;
            }
        }

        private void DrawTopBar(FreeCompanyDetails? details)
        {
            float scale = PlayerPassportComponents.Scale;

            using (ImRaii.PushFont(UiBuilder.IconFont))
            using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.Accent))
                ImGui.TextUnformatted(FontAwesomeIcon.ShieldAlt.ToIconString());

            ImGui.SameLine(0, 6f * scale);
            using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                ImGui.TextUnformatted("Free Company");

            if (_isLoading)
            {
                ImGui.SameLine(0, 8f * scale);
                using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.Accent))
                    ImGui.TextUnformatted("Refreshing...");
            }

            // Right-aligned utility buttons: Refresh, Lodestone, Collapse, Close
            float btnW = 24f * scale;
            float gap = 4f * scale;
            int btnCount = details != null ? 4 : 2;
            float totalW = btnW * btnCount + gap * (btnCount - 1);
            float contentRight = ImGui.GetWindowContentRegionMax().X;
            ImGui.SameLine(Math.Max(ImGui.GetCursorPosX() + 6f * scale, contentRight - totalW));

            using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(5f * scale, 3.5f * scale)))
            {
                if (details != null)
                {
                    using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                    {
                        if (ImGuiComponents.IconButton("##FcWinRefresh", FontAwesomeIcon.Sync))
                            LoadAsync();
                    }
                    Utils.SetHoverTooltip("Refresh Free Company data");

                    ImGui.SameLine(0, gap);
                    using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.AccentBright))
                    {
                        if (ImGuiComponents.IconButton("##FcWinLodestone", FontAwesomeIcon.ExternalLinkAlt))
                        {
                            var fc = details.FreeCompany;
                            string worldName = fc.WorldId.HasValue ? Utils.GetWorldName(fc.WorldId.Value) : string.Empty;
                            string cacheKey = LodestoneCrestService.BuildCacheKey(fc.FreeCompanyId, fc.Name, fc.WorldId);
                            string url = LodestoneCrestService.GetLodestoneUrl(fc.FreeCompanyId, cacheKey, fc.Name, worldName);
                            try { Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }); } catch { }
                        }
                    }
                    Utils.SetHoverTooltip("Open on Lodestone");

                    ImGui.SameLine(0, gap);
                    using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                    {
                        if (ImGuiComponents.IconButton("##FcWinCollapse", FontAwesomeIcon.ChevronUp))
                        {
                            _expandedSize = ImGui.GetWindowSize();
                            _isCollapsed = true;
                        }
                    }
                    Utils.SetHoverTooltip("Collapse to mini card");

                    ImGui.SameLine(0, gap);
                }

                using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                using (ImRaii.PushColor(ImGuiCol.ButtonHovered, PlayerPassportComponents.DestructiveBg))
                {
                    if (ImGuiComponents.IconButton("##FcWinClose", FontAwesomeIcon.Times))
                        IsOpen = false;
                }
                Utils.SetHoverTooltip("Close");
            }

            ImGuiHelpers.ScaledDummy(2f);
        }

        private void DrawCollapsedMiniCard(FreeCompanyDetails details)
        {
            float scale = PlayerPassportComponents.Scale;
            var fc = details.FreeCompany;
            string dispFcTag = Anonymizer.FcTag(fc.Tag);
            string displayName = !string.IsNullOrWhiteSpace(fc.Name) ? Anonymizer.FcName(fc.Name) : (!string.IsNullOrEmpty(dispFcTag) ? $"<{dispFcTag}>" : $"FC #{fc.FreeCompanyId}");
            string worldName = fc.WorldId.HasValue ? Utils.GetWorldName(fc.WorldId.Value) : "---";
            string cacheKey = LodestoneCrestService.BuildCacheKey(fc.FreeCompanyId, fc.Name, fc.WorldId);
            var crestLayers = Anonymizer.Enabled ? null : LodestoneCrestService.TryGetCrestLayers(cacheKey);

            if (ImGui.BeginTable("##FcMiniTbl", 3, ImGuiTableFlags.SizingFixedFit, new Vector2(ImGui.GetContentRegionAvail().X, 0)))
            {
                ImGui.TableSetupColumn("##Crest", ImGuiTableColumnFlags.WidthFixed, 38f * scale);
                ImGui.TableSetupColumn("##Info", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("##Btns", ImGuiTableColumnFlags.WidthFixed, 54f * scale);
                ImGui.TableNextRow();

                ImGui.TableNextColumn();
                DrawFcCrest(crestLayers, !string.IsNullOrEmpty(dispFcTag) ? dispFcTag : displayName, 36f * scale);

                ImGui.TableNextColumn();
                using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextPrimary))
                    ImGui.TextUnformatted(displayName);
                if (!string.IsNullOrEmpty(dispFcTag))
                {
                    ImGui.SameLine(0, 5f * scale);
                    PlayerPassportComponents.DrawBadge($"<{dispFcTag}>", PlayerPassportComponents.AccentBg, PlayerPassportComponents.AccentBright);
                }

                using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                    ImGui.TextUnformatted($"{worldName}  ·  {details.CurrentMembers.Count} current");

                ImGui.TableNextColumn();
                using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(5f * scale, 3.5f * scale)))
                {
                    using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                    {
                        if (ImGuiComponents.IconButton("##FcMiniExpand", FontAwesomeIcon.ChevronDown))
                        {
                            _isCollapsed = false;
                            _restoreExpandedSize = true;
                        }
                    }
                    Utils.SetHoverTooltip("Expand Free Company card");

                    ImGui.SameLine(0, 4f * scale);
                    using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                    using (ImRaii.PushColor(ImGuiCol.ButtonHovered, PlayerPassportComponents.DestructiveBg))
                    {
                        if (ImGuiComponents.IconButton("##FcMiniClose", FontAwesomeIcon.Times))
                            IsOpen = false;
                    }
                    Utils.SetHoverTooltip("Close");
                }

                ImGui.EndTable();
            }
        }

        private void DrawHeroCard(FreeCompanyDetails details)
        {
            float scale = PlayerPassportComponents.Scale;
            var fc = details.FreeCompany;
            string dispFcTag = Anonymizer.FcTag(fc.Tag);
            string headerName = !string.IsNullOrWhiteSpace(fc.Name) ? Anonymizer.FcName(fc.Name) : (!string.IsNullOrEmpty(dispFcTag) ? $"<{dispFcTag}>" : $"FC #{fc.FreeCompanyId}");
            string worldName = fc.WorldId.HasValue ? Utils.GetWorldName(fc.WorldId.Value) : "---";
            string cacheKey = LodestoneCrestService.BuildCacheKey(fc.FreeCompanyId, fc.Name, fc.WorldId);
            var crestLayers = Anonymizer.Enabled ? null : LodestoneCrestService.TryGetCrestLayers(cacheKey);
            bool isRecent = fc.LastSeenAt > 0 && (Tools.UnixTime - fc.LastSeenAt) < 600;

            PlayerPassportComponents.DrawRoundedCard("FcHeroCard", 0f, PlayerPassportComponents.HeroBg, () =>
            {
                if (ImGui.BeginTable("##FcHeroLayout", 3, ImGuiTableFlags.None, new Vector2(ImGui.GetContentRegionAvail().X, 0)))
                {
                    ImGui.TableSetupColumn("##CrestCol", ImGuiTableColumnFlags.WidthFixed, 68f * scale);
                    ImGui.TableSetupColumn("##DetailsCol", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("##StatusCol", ImGuiTableColumnFlags.WidthFixed, 108f * scale);
                    ImGui.TableNextRow();

                    // Left: Lodestone FC Crest (click to force-refresh)
                    ImGui.TableNextColumn();
                    DrawFcCrest(crestLayers, !string.IsNullOrEmpty(dispFcTag) ? dispFcTag : headerName, 60f * scale);
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                        ImGui.SetTooltip(crestLayers != null
                            ? "Free Company Crest (from Lodestone)\nClick to refresh crest"
                            : "Free Company Crest\nClick to fetch/refresh from Lodestone");
                    }
                    if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                    {
                        LodestoneCrestService.RequestCrest(fc.FreeCompanyId, fc.Name, fc.WorldId, worldName, forceRefresh: true);
                    }

                    // Middle: Name + Tag + Match Badge + Metadata
                    ImGui.TableNextColumn();
                    ImGui.SetWindowFontScale(1.30f);
                    using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextPrimary))
                        ImGui.TextUnformatted(headerName);
                    ImGui.SetWindowFontScale(1.0f);
                    if (ImGui.IsItemHovered())
                        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                        ImGui.SetClipboardText(headerName);
                    Utils.SetHoverTooltip($"Click to copy: {headerName}");

                    if (!string.IsNullOrEmpty(dispFcTag))
                    {
                        ImGui.SameLine(0, 7f * scale);
                        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 3f * scale);
                        PlayerPassportComponents.DrawBadge($"<{dispFcTag}>", PlayerPassportComponents.AccentBg, PlayerPassportComponents.AccentBright);
                        if (ImGui.IsItemHovered())
                            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                        if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                            ImGui.SetClipboardText(dispFcTag);
                        Utils.SetHoverTooltip($"Click to copy FC tag: {dispFcTag}");
                    }

                    ImGui.SameLine(0, 6f * scale);
                    var (badgeLabel, badgeBg, badgeText) = details.Kind switch
                    {
                        FcTrackKind.Solid => ("Solid · FC ID", PlayerPassportComponents.ManualBadgeBg, PlayerPassportComponents.ManualBadgeText),
                        FcTrackKind.Potential => ("Potential · Ambiguous Tag", new Vector4(0.45f, 0.36f, 0.12f, 0.65f), ImGuiColors.DalamudYellow),
                        _ => ("Soft · Tag Only", PlayerPassportComponents.AutoBadgeBg, PlayerPassportComponents.AutoBadgeText),
                    };
                    PlayerPassportComponents.DrawBadge(badgeLabel, badgeBg, badgeText);

                    // Subtitle line: World · Master · Roster · Estate
                    using (ImRaii.PushFont(UiBuilder.IconFont))
                    using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.Accent))
                        ImGui.TextUnformatted(FontAwesomeIcon.Globe.ToIconString());
                    ImGui.SameLine(0, 5f * scale);
                    using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextPrimary))
                        ImGui.TextUnformatted(worldName);

                    if (!string.IsNullOrWhiteSpace(fc.MasterName))
                    {
                        ImGui.SameLine(0, 8f * scale);
                        using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextMuted))
                            ImGui.TextUnformatted("·");
                        ImGui.SameLine(0, 8f * scale);
                        using (ImRaii.PushFont(UiBuilder.IconFont))
                        using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.Accent))
                            ImGui.TextUnformatted(FontAwesomeIcon.Crown.ToIconString());
                        ImGui.SameLine(0, 4f * scale);
                        using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                            ImGui.TextUnformatted(Anonymizer.PlayerName(fc.MasterName));
                    }

                    if (fc.MemberCount is > 0)
                    {
                        ImGui.SameLine(0, 8f * scale);
                        using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextMuted))
                            ImGui.TextUnformatted("·");
                        ImGui.SameLine(0, 8f * scale);
                        using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                            ImGui.TextUnformatted($"Roster: {fc.MemberCount.Value}");
                    }

                    // Second metadata line: Estate · FC ID · First Seen
                    var subParts = new List<string>();
                    if (!string.IsNullOrWhiteSpace(fc.EstateName)) subParts.Add($"Estate: {fc.EstateName}");
                    if (fc.FirstSeenAt > 0) subParts.Add($"First seen: {Tools.ToTimeSinceString(fc.FirstSeenAt)}");
                    if (details.Kind == FcTrackKind.Solid && fc.FreeCompanyId != 0) subParts.Add($"ID: {fc.FreeCompanyId}");

                    if (subParts.Count > 0)
                    {
                        using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextMuted))
                            ImGui.TextUnformatted(string.Join("  ·  ", subParts));

                        if (details.Kind == FcTrackKind.Solid && fc.FreeCompanyId != 0)
                        {
                            ImGui.SameLine(0, 6f * scale);
                            Utils.CopyButton(fc.FreeCompanyId.ToString(), "##FcWinCopyId");
                        }
                    }

                    // Right: Last Seen status pill
                    ImGui.TableNextColumn();
                    string lastSeenVal = fc.LastSeenAt > 0 ? Tools.ToTimeSinceString(fc.LastSeenAt) : "Unknown";
                    PlayerPassportComponents.DrawStatusPill("Last Seen", lastSeenVal, isRecent);

                    ImGui.EndTable();
                }

                // Tag conflict warning + jump pills
                if (details.HasTagConflict && details.ConflictingFreeCompanies.Count > 0)
                {
                    ImGuiHelpers.ScaledDummy(3f);
                    using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.DalamudYellow))
                    {
                        ImGui.TextUnformatted(details.Kind == FcTrackKind.Potential
                            ? $"Tag <{dispFcTag}> is shared by {details.ConflictingFreeCompanies.Count} distinct FCs (soft-matching disabled):"
                            : $"Tag <{dispFcTag}> is also used by {details.ConflictingFreeCompanies.Count} other ID'd FC(s) — soft-matching disabled:");
                    }
                    for (int c = 0; c < details.ConflictingFreeCompanies.Count; c++)
                    {
                        var other = details.ConflictingFreeCompanies[c];
                        ImGui.SameLine(0, 6f * scale);
                        string btnLabel = !string.IsNullOrWhiteSpace(other.Name) ? Anonymizer.FcName(other.Name) : $"FC #{other.FreeCompanyId}";
                        if (ImGui.SmallButton($"{btnLabel}##FcWinJump_{other.FreeCompanyId}"))
                        {
                            Plugin.Instance.OpenFreeCompanyWindow(other.FreeCompanyId, other.Tag, other.WorldId, FcTrackKind.Solid);
                        }
                    }
                }
            });
        }

        private static void DrawFcCrest(IDalamudTextureWrap[]? layers, string fallbackText, float size)
        {
            if (layers is { Length: > 0 })
            {
                float scale = PlayerPassportComponents.Scale;
                var pos = ImGui.GetCursorScreenPos();
                var dim = new Vector2(size, size);
                var dl = ImGui.GetWindowDrawList();
                float rounding = 8f * scale;

                // Subtle crest backdrop
                dl.AddRectFilled(pos, pos + dim, PlayerPassportComponents.U32(PlayerPassportComponents.CardBgInner), rounding);

                for (int i = 0; i < layers.Length; i++)
                {
                    var tex = layers[i];
                    if (tex != null)
                        dl.AddImageRounded(tex.Handle, pos, pos + dim, Vector2.Zero, Vector2.One, 0xFFFFFFFF, rounding);
                }

                ImGui.Dummy(dim);
                return;
            }

            PlayerPassportComponents.DrawMonogramCrest(fallbackText, size);
        }

        private void DrawTabStrip(FreeCompanyDetails details)
        {
            float scale = PlayerPassportComponents.Scale;

            string currLabel = details.Kind == FcTrackKind.Potential
                ? $"Potential Current ({details.CurrentMembers.Count})"
                : $"Current Members ({details.CurrentMembers.Count})";
            if (PlayerPassportComponents.DrawNavTab(FontAwesomeIcon.Users, currLabel, _activeTab == FcTab.CurrentMembers, "FcCurr"))
                _activeTab = FcTab.CurrentMembers;

            ImGui.SameLine(0, 6f * scale);
            string pastLabel = details.Kind == FcTrackKind.Potential
                ? $"Potential Past ({details.PastMembers.Count})"
                : $"Past Members ({details.PastMembers.Count})";
            if (PlayerPassportComponents.DrawNavTab(FontAwesomeIcon.History, pastLabel, _activeTab == FcTab.PastMembers, "FcPast"))
                _activeTab = FcTab.PastMembers;

            if (details.Kind == FcTrackKind.Solid && details.HasTagConflict)
            {
                ImGui.SameLine(0, 6f * scale);
                if (PlayerPassportComponents.DrawNavTab(FontAwesomeIcon.QuestionCircle, $"Potential ({details.PotentialMembers.Count})", _activeTab == FcTab.PotentialMembers, "FcPot"))
                    _activeTab = FcTab.PotentialMembers;
            }

            ImGui.SameLine(0, 6f * scale);
            string histLabel = details.Kind == FcTrackKind.Solid
                ? $"Name & Tag History ({details.NameHistories.Count}/{details.TagHistories.Count})"
                : "Name & Tag History";
            if (PlayerPassportComponents.DrawNavTab(FontAwesomeIcon.Tags, histLabel, _activeTab == FcTab.NameTagHistory, "FcHist"))
                _activeTab = FcTab.NameTagHistory;
        }

        private void DrawMembersSection(string tableId, List<FreeCompanyMemberRow> members, bool showCurrentFc)
        {
            float scale = PlayerPassportComponents.Scale;

            // Search filter input
            ImGui.SetNextItemWidth(Math.Min(260f * scale, ImGui.GetContentRegionAvail().X));
            ImGui.InputTextWithHint("##FcMemberFilter", "Filter members by name, world, FC...", ref _memberFilter, 64);

            string q = _memberFilter.Trim();
            List<FreeCompanyMemberRow> filtered = string.IsNullOrEmpty(q)
                ? members
                : members.Where(m =>
                    m.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || (m.HomeWorldId.HasValue && Utils.GetWorldName(m.HomeWorldId.Value).Contains(q, StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrEmpty(m.CurrentFcTag) && m.CurrentFcTag.Contains(q.Trim('<', '>'), StringComparison.OrdinalIgnoreCase)))
                    .ToList();

            ImGuiHelpers.ScaledDummy(2f);

            if (filtered.Count == 0)
            {
                using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextMuted))
                    ImGui.TextUnformatted(members.Count == 0
                        ? (showCurrentFc ? "No past members recorded." : "No current members recorded.")
                        : "No members match the current filter.");
                return;
            }

            int cols = showCurrentFc ? 6 : 5;
            if (ImGui.BeginTable(tableId, cols,
                ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp,
                Vector2.Zero))
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Match", ImGuiTableColumnFlags.WidthFixed, 68f * scale);
                ImGui.TableSetupColumn("Player", ImGuiTableColumnFlags.WidthStretch, 2.0f);
                ImGui.TableSetupColumn("World", ImGuiTableColumnFlags.WidthFixed, 95f * scale);
                ImGui.TableSetupColumn("First Seen in FC", ImGuiTableColumnFlags.WidthFixed, 108f * scale);
                ImGui.TableSetupColumn("Last Seen in FC", ImGuiTableColumnFlags.WidthFixed, 108f * scale);
                if (showCurrentFc)
                    ImGui.TableSetupColumn("Current FC", ImGuiTableColumnFlags.WidthFixed, 95f * scale);
                ImGui.TableHeadersRow();

                unsafe
                {
                    var clipper = new ImGuiListClipper();
                    clipper.Begin(filtered.Count);
                    try
                    {
                        while (clipper.Step())
                        {
                            for (int i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                            {
                                var m = filtered[i];
                                ImGui.TableNextRow();
                                ImGui.TableNextColumn();

                                var (mLabel, mCol) = m.MatchKind switch
                                {
                                    FcMemberMatchKind.Solid => ("Solid", ImGuiColors.HealerGreen),
                                    FcMemberMatchKind.Potential => ("Potential", ImGuiColors.DalamudYellow),
                                    _ => ("Soft", ImGuiColors.DalamudGrey),
                                };
                                bool rowClicked;
                                bool fcClicked = false;
                                using (ImRaii.PushColor(ImGuiCol.Text, mCol))
                                {
                                    rowClicked = ImGui.Selectable($"{mLabel}##FcWinMem_{tableId}_{m.ContentId}", false, ImGuiSelectableFlags.SpanAllColumns);
                                }

                                ImGui.TableNextColumn();
                                ImGui.TextUnformatted(Anonymizer.PlayerName(m.Name));

                                ImGui.TableNextColumn();
                                ImGui.TextUnformatted(m.HomeWorldId.HasValue ? Utils.GetWorldName(m.HomeWorldId.Value) : "---");

                                ImGui.TableNextColumn();
                                ImGui.TextUnformatted(m.FirstSeenInFc > 0 ? Tools.ToTimeSinceString(m.FirstSeenInFc) : "---");

                                ImGui.TableNextColumn();
                                ImGui.TextUnformatted(m.LastSeenInFc > 0 ? Tools.ToTimeSinceString(m.LastSeenInFc) : "---");

                                if (showCurrentFc)
                                {
                                    ImGui.TableNextColumn();
                                    if (!string.IsNullOrEmpty(m.CurrentFcTag))
                                    {
                                        string dispCurrFc = Anonymizer.FcTagBracketed(m.CurrentFcTag);
                                        using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.AccentBright))
                                            ImGui.TextUnformatted(dispCurrFc);
                                        if (ImGui.IsItemHovered())
                                            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                                        if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                                            fcClicked = true;
                                        Utils.SetHoverTooltip($"Click to open Free Company {dispCurrFc}");
                                    }
                                    else
                                    {
                                        ImGui.TextDisabled("(No FC)");
                                    }
                                }

                                if (fcClicked && !string.IsNullOrEmpty(m.CurrentFcTag))
                                    Plugin.Instance.OpenFreeCompanyWindowByTag(null, m.CurrentFcTag, m.HomeWorldId);
                                else if (rowClicked)
                                    Plugin.Instance.OpenDetailsWindow(m.ContentId);
                            }
                        }
                    }
                    finally
                    {
                        clipper.End();
                    }
                }

                ImGui.EndTable();
            }
        }

        private static void DrawNameTagHistorySection(FreeCompanyDetails details)
        {
            if (details.Kind != FcTrackKind.Solid)
            {
                ImGuiHelpers.ScaledDummy(6f);
                using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextMuted))
                    ImGui.TextWrapped("Name & Tag history is tracked once a Free Company is confirmed by ID (Solid match). Examine any member or view their Company Profile in-game to confirm this Free Company.");
                return;
            }

            if (ImGui.BeginTable("##FcWinHistSplit", 2, ImGuiTableFlags.SizingStretchSame, Vector2.Zero))
            {
                ImGui.TableSetupColumn("##FcWinNamesCol");
                ImGui.TableSetupColumn("##FcWinTagsCol");
                ImGui.TableNextRow();

                ImGui.TableNextColumn();
                using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.AccentBright))
                    ImGui.TextUnformatted($"Name History ({details.NameHistories.Count})");
                if (ImGui.BeginTable("##FcWinNameHistTbl", 2, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY, Vector2.Zero))
                {
                    ImGui.TableSetupScrollFreeze(0, 1);
                    ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("Recorded", ImGuiTableColumnFlags.WidthFixed, 100f * ImGuiHelpers.GlobalScale);
                    ImGui.TableHeadersRow();

                    foreach (var nh in details.NameHistories)
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(Anonymizer.FcName(nh.Name));
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(nh.CreatedAt > 0 ? Tools.ToTimeSinceString(nh.CreatedAt) : "---");
                    }
                    ImGui.EndTable();
                }

                ImGui.TableNextColumn();
                using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.AccentBright))
                    ImGui.TextUnformatted($"Tag History ({details.TagHistories.Count})");
                if (ImGui.BeginTable("##FcWinTagHistTbl", 2, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY, Vector2.Zero))
                {
                    ImGui.TableSetupScrollFreeze(0, 1);
                    ImGui.TableSetupColumn("Tag", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("Recorded", ImGuiTableColumnFlags.WidthFixed, 100f * ImGuiHelpers.GlobalScale);
                    ImGui.TableHeadersRow();

                    foreach (var th in details.TagHistories)
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(Anonymizer.FcTagBracketed(th.Tag));
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(th.CreatedAt > 0 ? Tools.ToTimeSinceString(th.CreatedAt) : "---");
                    }
                    ImGui.EndTable();
                }

                ImGui.EndTable();
            }
        }

        public void Dispose()
        {
            GC.SuppressFinalize(this);
        }
    }
}
