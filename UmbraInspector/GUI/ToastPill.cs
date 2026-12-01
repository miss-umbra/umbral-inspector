using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace UmbraInspector.GUI;

/// <summary>
/// Independent notification pill drawn on the main game viewport foreground
/// that shows plugin alerts for a few seconds, then fades out.
/// Modeled after the Astra Companion ToastPill.
/// </summary>
public static class ToastPill
{
    private const long ShowMs = 5000;
    private const long FadeMs = 250;
    private const int MaxVisible = 4;

    private static readonly Vector4 ColBg = new(0.180f, 0.140f, 0.255f, 1f);
    private static readonly Vector4 ColBorder = new(0.545f, 0.445f, 0.700f, 1f);
    private static readonly Vector4 ColText = new(0.950f, 0.935f, 0.985f, 1f);

    private sealed class ToastEntry
    {
        public required string Text { get; init; }
        public required long ShownAt { get; init; }
        public Action? OnClick { get; init; }
        public Vector4? AccentColor { get; init; }
    }

    private static readonly object Gate = new();
    private static readonly List<ToastEntry> Entries = new();

    public static void Show(string message, Action? onClick = null, Vector4? accentColor = null)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        var entry = new ToastEntry
        {
            Text = message.Trim(),
            ShownAt = Environment.TickCount64,
            OnClick = onClick,
            AccentColor = accentColor,
        };

        lock (Gate)
        {
            Entries.Add(entry);
            if (Entries.Count > MaxVisible)
                Entries.RemoveRange(0, Entries.Count - MaxVisible);
        }
    }

    public static void Clear()
    {
        lock (Gate)
            Entries.Clear();
    }

    public static void Draw()
    {
        List<ToastEntry>? snapshot = null;
        long now = Environment.TickCount64;

        lock (Gate)
        {
            for (int i = Entries.Count - 1; i >= 0; i--)
            {
                if (now - Entries[i].ShownAt >= ShowMs)
                    Entries.RemoveAt(i);
            }

            if (Entries.Count == 0)
                return;

            snapshot = new List<ToastEntry>(Entries);
        }

        float scale = ImGuiHelpers.GlobalScale;
        var viewport = ImGui.GetMainViewport();
        float maxWidth = MathF.Min(420f * scale, MathF.Max(120f * scale, viewport.WorkSize.X * 0.6f));
        float padX = 14f * scale;
        float padY = 6f * scale;
        float gapY = 6f * scale;
        float cursorY = viewport.WorkPos.Y + (28f * scale);

        var drawList = ImGui.GetForegroundDrawList(viewport);
        ToastEntry? clickedEntry = null;

        for (int i = snapshot.Count - 1; i >= 0; i--)
        {
            var entry = snapshot[i];
            long age = now - entry.ShownAt;
            if (age < 0 || age >= ShowMs)
                continue;

            float alpha = age < FadeMs
                ? age / (float)FadeMs
                : age > ShowMs - FadeMs
                    ? (ShowMs - age) / (float)FadeMs
                    : 1f;
            alpha = Math.Clamp(alpha, 0f, 1f);

            string shown = Truncate(entry.Text, maxWidth - (2f * padX));
            Vector2 textSize = ImGui.CalcTextSize(shown);
            Vector2 size = new(textSize.X + (2f * padX), textSize.Y + (2f * padY));

            // Centered near the top of the main viewport, sliding down slightly on fade-in.
            float slide = (1f - MathF.Min(1f, alpha)) * 6f * scale;
            Vector2 min = new(
                viewport.WorkPos.X + ((viewport.WorkSize.X - size.X) * 0.5f),
                cursorY - slide);
            Vector2 max = min + size;
            float radius = size.Y * 0.5f;

            bool hovered = entry.OnClick != null && ImGui.IsMouseHoveringRect(min, max, false);
            if (hovered)
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                    clickedEntry = entry;
            }

            Vector4 borderBase = entry.AccentColor ?? ColBorder;
            float borderAlpha = hovered ? 0.90f * alpha : 0.55f * alpha;

            drawList.AddRectFilled(min, max, ToU32(ColBg, 0.97f * alpha), radius);
            drawList.AddRect(min, max, ToU32(borderBase, borderAlpha), radius, ImDrawFlags.None, 1f * scale);
            drawList.AddText(
                new Vector2(min.X + padX, min.Y + padY),
                ToU32(ColText, alpha),
                shown);

            cursorY += size.Y + gapY;
        }

        if (clickedEntry != null)
        {
            lock (Gate)
                Entries.Remove(clickedEntry);

            clickedEntry.OnClick?.Invoke();
        }
    }

    private static uint ToU32(Vector4 color, float alpha)
        => ImGui.ColorConvertFloat4ToU32(new Vector4(color.X, color.Y, color.Z, alpha));

    private static string Truncate(string value, float maxTextWidth)
    {
        if (ImGui.CalcTextSize(value).X <= maxTextWidth)
            return value;

        const string ellipsis = "…";
        int end = value.Length;
        while (end > 1 && ImGui.CalcTextSize(value[..end] + ellipsis).X > maxTextWidth)
            end--;

        return value[..end].TrimEnd() + ellipsis;
    }
}
