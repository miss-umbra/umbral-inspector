using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using UmbraInspector.Database;
using UmbraInspector.Handlers;
using System;
using System.Numerics;

namespace UmbraInspector.GUI
{
    public class CategoryTagManagerWindow : Window, IDisposable
    {
        private const string WindowId = "###UmbraInspectorCategoryTagManager";
        private static CategoryTagManagerWindow _instance = null!;
        public static CategoryTagManagerWindow Instance => _instance;

        // Curated readable FFXIV UIColor RowIds for nameplates and UI badges
        internal static readonly uint[] SwatchColorIds =
        [
            0,   // None / Default
            1,   // White
            14,  // Soft Red
            17,  // Crimson
            25,  // Orange
            31,  // Gold / Yellow
            42,  // Lime Green
            43,  // Emerald Green
            45,  // Mint
            37,  // Cyan / Sky
            34,  // Cerulean Blue
            48,  // Royal Blue
            52,  // Lavender
            54,  // Violet
            57,  // Magenta / Pink
            508, // Bright Red
            518, // Warm Gold
            522, // Soft Pink
            541, // Pastel Purple
            559, // Teal
        ];

        // Category editor state
        private long? _editingCategoryId;
        private string _catName = string.Empty;
        private uint _catColor;
        private string _catIcon = string.Empty;
        private bool _catProximityAlert;
        private bool _catSticky;
        private string _catStatus = string.Empty;

        // Tag editor state
        private long? _editingTagId;
        private string _tagName = string.Empty;
        private uint _tagColor = 541;
        private string _tagIcon = string.Empty;
        private string _tagStatus = string.Empty;

        // Optional one-shot tab selection when opened from another window (0 = Categories, 1 = Tags)
        private int? _requestedTab;

        public void OpenToTab(bool tagsTab)
        {
            _requestedTab = tagsTab ? 1 : 0;
            IsOpen = true;
        }

        public CategoryTagManagerWindow() : base($"Categories & Tags Manager{WindowId}", ImGuiWindowFlags.None)
        {
            _instance = this;
            Size = new Vector2(640, 480);
            SizeCondition = ImGuiCond.FirstUseEver;
            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = new Vector2(520, 380),
                MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
            };
        }

        public override void Draw()
        {
            using var tabs = ImRaii.TabBar("##CatTagMgrTabs");
            if (!tabs)
                return;

            var catTabFlags = _requestedTab == 0 ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
            var tagTabFlags = _requestedTab == 1 ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
            _requestedTab = null;

            using (var catTab = ImRaii.TabItem($"Categories ({PersistenceContext._allCategories.Count})###CatsTab", catTabFlags))
            {
                if (catTab)
                    DrawCategoriesTab();
            }

            using (var tagTab = ImRaii.TabItem($"Tags ({PersistenceContext._allTags.Count})###TagsTab", tagTabFlags))
            {
                if (tagTab)
                    DrawTagsTab();
            }
        }

        private void DrawCategoriesTab()
        {
            float scale = ImGuiHelpers.GlobalScale;

            ImGui.TextDisabled("Higher-ranked categories take priority for in-world player nameplate coloring.");
            ImGuiHelpers.ScaledDummy(4f);

            // Editor panel
            ImGui.Text(_editingCategoryId.HasValue ? "Edit Category" : "New Category");
            ImGui.SetNextItemWidth(180f * scale);
            ImGui.InputTextWithHint("##CatName", "Category name...", ref _catName, 64);

            ImGui.SameLine();
            ImGui.Checkbox("Proximity Alert##CatProxAlert", ref _catProximityAlert);
            Utils.SetHoverTooltip("Notify when a player in this category appears nearby (unless overridden per player).");

            ImGui.SameLine();
            ImGui.Checkbox("Sticky##CatSticky", ref _catSticky);
            Utils.SetHoverTooltip("Show this category as its own group in the Nearby window. Otherwise, players are mixed into Others.");

            DrawColorSwatchPicker("Color", ref _catColor, "Cat");

            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Save, _editingCategoryId.HasValue ? "Save Category##SaveCat" : "Create Category##SaveCat"))
            {
                if (PersistenceContext.SaveCategory(_editingCategoryId, _catName, _catColor, _catIcon, _catProximityAlert, _catSticky))
                {
                    _catStatus = _editingCategoryId.HasValue ? "Category updated." : "Category created.";
                    ResetCategoryEditor();
                    NotifyDataChanged();
                }
                else
                {
                    _catStatus = "Name must be non-empty and unique.";
                }
            }

            if (_editingCategoryId.HasValue)
            {
                ImGui.SameLine();
                if (ImGui.Button("Cancel##CancelCatEdit"))
                    ResetCategoryEditor();
            }

            if (!string.IsNullOrEmpty(_catStatus))
            {
                ImGui.SameLine();
                ImGui.TextColored(ImGuiColors.HealerGreen, _catStatus);
            }

            ImGuiHelpers.ScaledDummy(4f);
            ImGui.Separator();
            ImGuiHelpers.ScaledDummy(4f);

            var categories = PersistenceContext._allCategories;
            if (categories.Count == 0)
            {
                ImGui.TextDisabled("No categories defined yet.");
                return;
            }

            var tableFlags = ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp;
            if (ImGui.BeginTable("##CategoriesMgrTbl", 6, tableFlags, Vector2.Zero))
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Rank", ImGuiTableColumnFlags.WidthFixed, 62f * scale);
                ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("Color", ImGuiTableColumnFlags.WidthFixed, 70f * scale);
                ImGui.TableSetupColumn("Alert", ImGuiTableColumnFlags.WidthFixed, 48f * scale);
                ImGui.TableSetupColumn("Sticky", ImGuiTableColumnFlags.WidthFixed, 52f * scale);
                ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed, 108f * scale);
                ImGui.TableHeadersRow();

                for (int i = 0; i < categories.Count; i++)
                {
                    var cat = categories[i];
                    ImGui.TableNextRow();
                    ImGui.PushID((int)cat.Id);

                    // Rank reorder
                    ImGui.TableNextColumn();
                    using (ImRaii.Disabled(i == 0))
                    {
                        if (ImGuiComponents.IconButton("##Up", FontAwesomeIcon.ArrowUp))
                        {
                            PersistenceContext.MoveCategoryRank(cat.Id, -1);
                            NotifyDataChanged();
                        }
                    }
                    ImGui.SameLine(0, 3f * scale);
                    using (ImRaii.Disabled(i == categories.Count - 1))
                    {
                        if (ImGuiComponents.IconButton("##Down", FontAwesomeIcon.ArrowDown))
                        {
                            PersistenceContext.MoveCategoryRank(cat.Id, 1);
                            NotifyDataChanged();
                        }
                    }

                    // Name
                    ImGui.TableNextColumn();
                    var col = Utils.GetUiColor(cat.Color, ImGuiColors.DalamudWhite);
                    using (ImRaii.PushColor(ImGuiCol.Text, col))
                        ImGui.TextUnformatted(cat.Name);

                    // Color ID
                    ImGui.TableNextColumn();
                    if (cat.Color == 0)
                    {
                        ImGui.TextDisabled("None");
                    }
                    else
                    {
                        ImGui.ColorButton("##CatColPreview", col, ImGuiColorEditFlags.NoTooltip | ImGuiColorEditFlags.NoPicker, new Vector2(14f * scale, 14f * scale));
                        ImGui.SameLine(0, 4f * scale);
                        ImGui.TextDisabled($"#{cat.Color}");
                    }

                    // Alert toggle
                    ImGui.TableNextColumn();
                    bool alert = cat.ProximityAlert;
                    if (ImGui.Checkbox("##AlertChk", ref alert))
                    {
                        PersistenceContext.SaveCategory(cat.Id, cat.Name, cat.Color, cat.Icon, alert, cat.Sticky);
                        NotifyDataChanged();
                    }

                    // Sticky toggle
                    ImGui.TableNextColumn();
                    bool sticky = cat.Sticky;
                    if (ImGui.Checkbox("##StickyChk", ref sticky))
                    {
                        PersistenceContext.SaveCategory(cat.Id, cat.Name, cat.Color, cat.Icon, cat.ProximityAlert, sticky);
                        NotifyDataChanged();
                    }
                    Utils.SetHoverTooltip("Show as a separate group in Nearby window");

                    // Actions
                    ImGui.TableNextColumn();
                    if (ImGui.SmallButton("Edit##EditCat"))
                    {
                        _editingCategoryId = cat.Id;
                        _catName = cat.Name;
                        _catColor = cat.Color;
                        _catIcon = cat.Icon ?? string.Empty;
                        _catProximityAlert = cat.ProximityAlert;
                        _catSticky = cat.Sticky;
                        _catStatus = string.Empty;
                    }
                    ImGui.SameLine(0, 4f * scale);
                    using (ImRaii.PushColor(ImGuiCol.Button, ImGuiColors.DPSRed))
                    {
                        if (ImGui.SmallButton("Delete##DelCat"))
                        {
                            if (_editingCategoryId == cat.Id)
                                ResetCategoryEditor();
                            PersistenceContext.DeleteCategory(cat.Id);
                            NotifyDataChanged();
                        }
                    }

                    ImGui.PopID();
                }

                ImGui.EndTable();
            }
        }

        private void DrawTagsTab()
        {
            float scale = ImGuiHelpers.GlobalScale;

            ImGui.Text(_editingTagId.HasValue ? "Edit Tag" : "New Tag");
            ImGui.SetNextItemWidth(180f * scale);
            ImGui.InputTextWithHint("##TagName", "Tag name...", ref _tagName, 64);

            DrawColorSwatchPicker("Color", ref _tagColor, "Tag");

            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Save, _editingTagId.HasValue ? "Save Tag##SaveTag" : "Create Tag##SaveTag"))
            {
                if (PersistenceContext.SaveTag(_editingTagId, _tagName, _tagColor, _tagIcon))
                {
                    _tagStatus = _editingTagId.HasValue ? "Tag updated." : "Tag created.";
                    ResetTagEditor();
                    NotifyDataChanged();
                }
                else
                {
                    _tagStatus = "Name must be non-empty and unique.";
                }
            }

            if (_editingTagId.HasValue)
            {
                ImGui.SameLine();
                if (ImGui.Button("Cancel##CancelTagEdit"))
                    ResetTagEditor();
            }

            if (!string.IsNullOrEmpty(_tagStatus))
            {
                ImGui.SameLine();
                ImGui.TextColored(ImGuiColors.HealerGreen, _tagStatus);
            }

            ImGuiHelpers.ScaledDummy(4f);
            ImGui.Separator();
            ImGuiHelpers.ScaledDummy(4f);

            var tags = PersistenceContext._allTags;
            if (tags.Count == 0)
            {
                ImGui.TextDisabled("No tags defined yet.");
                return;
            }

            var tableFlags = ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp;
            if (ImGui.BeginTable("##TagsMgrTbl", 3, tableFlags, Vector2.Zero))
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Tag", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("Color", ImGuiTableColumnFlags.WidthFixed, 76f * scale);
                ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed, 108f * scale);
                ImGui.TableHeadersRow();

                for (int i = 0; i < tags.Count; i++)
                {
                    var tag = tags[i];
                    ImGui.TableNextRow();
                    ImGui.PushID((int)tag.Id);

                    ImGui.TableNextColumn();
                    var col = Utils.GetUiColor(tag.Color, ImGuiColors.ParsedPurple);
                    using (ImRaii.PushColor(ImGuiCol.Text, col))
                        ImGui.TextUnformatted($"#{tag.Name}");

                    ImGui.TableNextColumn();
                    ImGui.ColorButton("##TagColPreview", col, ImGuiColorEditFlags.NoTooltip | ImGuiColorEditFlags.NoPicker, new Vector2(14f * scale, 14f * scale));
                    ImGui.SameLine(0, 4f * scale);
                    ImGui.TextDisabled($"#{tag.Color}");

                    ImGui.TableNextColumn();
                    if (ImGui.SmallButton("Edit##EditTag"))
                    {
                        _editingTagId = tag.Id;
                        _tagName = tag.Name;
                        _tagColor = tag.Color;
                        _tagIcon = tag.Icon ?? string.Empty;
                        _tagStatus = string.Empty;
                    }
                    ImGui.SameLine(0, 4f * scale);
                    using (ImRaii.PushColor(ImGuiCol.Button, ImGuiColors.DPSRed))
                    {
                        if (ImGui.SmallButton("Delete##DelTag"))
                        {
                            if (_editingTagId == tag.Id)
                                ResetTagEditor();
                            PersistenceContext.DeleteTag(tag.Id);
                            NotifyDataChanged();
                        }
                    }

                    ImGui.PopID();
                }

                ImGui.EndTable();
            }
        }

        internal static void DrawColorSwatchPicker(string label, ref uint selectedColorId, string idSuffix)
        {
            float scale = ImGuiHelpers.GlobalScale;
            ImGui.TextUnformatted($"{label}:");
            ImGui.SameLine();

            for (int i = 0; i < SwatchColorIds.Length; i++)
            {
                uint cid = SwatchColorIds[i];
                if (i > 0 && i % 10 != 0)
                    ImGui.SameLine(0, 3f * scale);
                else if (i > 0)
                    ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 44f * scale);

                bool isSelected = selectedColorId == cid;
                var vec = cid == 0 ? new Vector4(0.25f, 0.25f, 0.28f, 1f) : Utils.GetUiColor(cid, ImGuiColors.DalamudWhite);

                using (ImRaii.PushStyle(ImGuiStyleVar.FrameBorderSize, isSelected ? 2f * scale : 0f))
                using (ImRaii.PushColor(ImGuiCol.Border, ImGuiColors.DalamudWhite))
                {
                    if (ImGui.ColorButton($"##Swatch_{idSuffix}_{cid}", vec, ImGuiColorEditFlags.NoTooltip, new Vector2(18f * scale, 18f * scale)))
                    {
                        selectedColorId = cid;
                    }
                }
                Utils.SetHoverTooltip(cid == 0 ? "No Color (Default)" : $"FFXIV UIColor #{cid}");
            }

            ImGui.SameLine(0, 8f * scale);
            int colorInt = (int)selectedColorId;
            ImGui.SetNextItemWidth(68f * scale);
            if (ImGui.InputInt($"##ColorIdInput_{idSuffix}", ref colorInt, 0, 0))
            {
                selectedColorId = (uint)Math.Clamp(colorInt, 0, ushort.MaxValue);
            }
            Utils.SetHoverTooltip("FFXIV UIColor RowId (0 = default)");
        }

        private void ResetCategoryEditor()
        {
            _editingCategoryId = null;
            _catName = string.Empty;
            _catColor = 0;
            _catIcon = string.Empty;
            _catProximityAlert = false;
            _catSticky = false;
        }

        private void ResetTagEditor()
        {
            _editingTagId = null;
            _tagName = string.Empty;
            _tagColor = 541;
            _tagIcon = string.Empty;
        }

        private static void NotifyDataChanged()
        {
            MainWindow.Instance.InvalidateSearchCache();
            Plugin.Instance.RefreshOpenDetailsWindows();
            NearbyPlayersWindow.Instance.RequestRebuild();
            NameplateHandler.RequestRedraw();
        }

        public void Dispose()
        {
            GC.SuppressFinalize(this);
        }
    }
}
