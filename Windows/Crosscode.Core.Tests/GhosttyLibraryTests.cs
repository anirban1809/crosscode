using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Xunit;

namespace Crosscode.Core.Tests;

/// <summary>
/// Compares the declarations in GhosttyLibrary.cs with the list of types that the library itself
/// can print. A mistake there would not be an error, but would damage memory.
/// </summary>
public sealed class GhosttyLibraryTests
{
    private static JsonObject Types()
    {
        Assert.SkipUnless(GhosttyLibrary.IsAvailable, "There is no Ghostty library for this computer in the folder Native.");
        string text = Marshal.PtrToStringUTF8(GhosttyLibrary.TypeList())!;
        return JsonNode.Parse(text)!["types"]!.AsObject();
    }

    [Fact]
    public void StructsHaveTheRightSize()
    {
        JsonObject types = Types();
        var sizes = new Dictionary<string, int>
        {
            ["GhosttyColorRgb"] = Unsafe.SizeOf<GhosttyColor>(),
            ["GhosttyString"] = Unsafe.SizeOf<GhosttyText>(),
            ["GhosttyCodepointBuffer"] = Unsafe.SizeOf<GhosttyCharacterBuffer>(),
            ["GhosttyTerminalModeConfig"] = Unsafe.SizeOf<GhosttyMode>(),
            ["GhosttyTerminalScrollbar"] = Unsafe.SizeOf<GhosttyScrollbar>(),
            ["GhosttyTerminalScrollViewport"] = Unsafe.SizeOf<GhosttyScrollTarget>(),
            ["GhosttySizeReportSize"] = Unsafe.SizeOf<GhosttySizeAnswer>(),
            ["GhosttyPointCoordinate"] = Unsafe.SizeOf<GhosttyCellPosition>(),
            ["GhosttyPoint"] = Unsafe.SizeOf<GhosttyPoint>(),
            ["GhosttyGridRef"] = Unsafe.SizeOf<GhosttyGridReference>(),
            ["GhosttySelection"] = Unsafe.SizeOf<GhosttySelection>(),
            ["GhosttySurfacePosition"] = Unsafe.SizeOf<GhosttySurfacePosition>(),
            ["GhosttySelectionGestureGeometry"] = Unsafe.SizeOf<GhosttyGestureGeometry>(),
            ["GhosttyRenderStateColors"] = Unsafe.SizeOf<GhosttyScreenColors>(),
            ["GhosttyRenderStateRowSelection"] = Unsafe.SizeOf<GhosttyRowSelection>(),
            ["GhosttyRenderStateCursor"] = Unsafe.SizeOf<GhosttyCursor>(),
            ["GhosttyStyle"] = Unsafe.SizeOf<GhosttyStyle>(),
            ["GhosttyKeyEventWin32"] = Unsafe.SizeOf<GhosttyWindowsKey>(),
            ["GhosttyMouseEncoderSize"] = Unsafe.SizeOf<GhosttyMouseSize>(),
            ["GhosttyMousePosition"] = Unsafe.SizeOf<GhosttyMousePosition>()
        };
        foreach ((string name, int size) in sizes)
        {
            int realSize = (int)types[name]!["size"]!;
            Assert.True(realSize == size, $"{name} has {realSize} bytes, but {size} here.");
        }
    }

    [Fact]
    public void FieldsAreInTheRightPlace()
    {
        JsonObject types = Types();
        void Check<Struct, Field>(string type, string field, ref Struct start, ref Field place)
        {
            long offset = Unsafe.ByteOffset(ref Unsafe.As<Struct, byte>(ref start), ref Unsafe.As<Field, byte>(ref place));
            long realOffset = (long)types[type]!["fields"]![field]!["offset"]!;
            Assert.True(realOffset == offset, $"{type}.{field} is at {realOffset}, but at {offset} here.");
        }

        var cursor = new GhosttyCursor();
        Check("GhosttyRenderStateCursor", "viewport_has_value", ref cursor, ref cursor.IsInViewport);
        Check("GhosttyRenderStateCursor", "viewport_x", ref cursor, ref cursor.Column);
        Check("GhosttyRenderStateCursor", "viewport_y", ref cursor, ref cursor.Row);
        Check("GhosttyRenderStateCursor", "visible", ref cursor, ref cursor.IsVisible);
        Check("GhosttyRenderStateCursor", "visual_style", ref cursor, ref cursor.Style);

        var colors = new GhosttyScreenColors();
        Check("GhosttyRenderStateColors", "background", ref colors, ref colors.Background);
        Check("GhosttyRenderStateColors", "foreground", ref colors, ref colors.Text);

        var style = new GhosttyStyle();
        Check("GhosttyStyle", "flags", ref style, ref style.Flags);

        var point = new GhosttyPoint();
        Check("GhosttyPoint", "value", ref point, ref point.Position);

        var target = new GhosttyScrollTarget();
        Check("GhosttyTerminalScrollViewport", "value", ref target, ref target.RowCount);

        var mode = new GhosttyMode();
        Check("GhosttyTerminalModeConfig", "value", ref mode, ref mode.IsOn);

        var selection = new GhosttySelection();
        Check("GhosttySelection", "end", ref selection, ref selection.End);
        Check("GhosttySelection", "rectangle", ref selection, ref selection.IsRectangle);

        var size = new GhosttySizeAnswer();
        Check("GhosttySizeReportSize", "columns", ref size, ref size.Columns);
        Check("GhosttySizeReportSize", "cell_width", ref size, ref size.CellWidth);

        var key = new GhosttyWindowsKey();
        Check("GhosttyKeyEventWin32", "scan_code", ref key, ref key.ScanCode);
        Check("GhosttyKeyEventWin32", "extended", ref key, ref key.IsExtended);
        Check("GhosttyKeyEventWin32", "unicode_char", ref key, ref key.Character);
    }

    [Theory]
    [InlineData("GhosttyTerminalOption", "USERDATA", (int)GhosttyTerminalOption.Owner)]
    [InlineData("GhosttyTerminalOption", "WRITE_PTY", (int)GhosttyTerminalOption.OnReply)]
    [InlineData("GhosttyTerminalOption", "TITLE_CHANGED", (int)GhosttyTerminalOption.OnTitleChange)]
    [InlineData("GhosttyTerminalOption", "SIZE", (int)GhosttyTerminalOption.OnSizeQuestion)]
    [InlineData("GhosttyTerminalOption", "COLOR_SCHEME", (int)GhosttyTerminalOption.OnColorSchemeQuestion)]
    [InlineData("GhosttyTerminalOption", "COLOR_PALETTE", (int)GhosttyTerminalOption.Palette)]
    [InlineData("GhosttyTerminalOption", "SELECTION", (int)GhosttyTerminalOption.Selection)]
    [InlineData("GhosttyTerminalOption", "RESIZE_PULL_SCROLLBACK", (int)GhosttyTerminalOption.ResizeBringsLinesBack)]
    [InlineData("GhosttyTerminalOption", "RENDER_HOLD", (int)GhosttyTerminalOption.OnPause)]
    [InlineData("GhosttyTerminalData", "SELECTION", (int)GhosttyTerminalData.Selection)]
    [InlineData("GhosttyTerminalData", "MODE", (int)GhosttyTerminalData.Mode)]
    [InlineData("GhosttyRenderStateData", "COLORS", (int)GhosttyRenderStateData.Colors)]
    [InlineData("GhosttyRenderStateRowCellsData", "HAS_STYLING", (int)GhosttyCellReaderData.HasStyle)]
    [InlineData("GhosttyKeyEncoderOption", "WIN32_INPUT", (int)GhosttyKeyEncoderOption.WindowsKeys)]
    [InlineData("GhosttyMouseEncoderOption", "TRACK_LAST_CELL", (int)GhosttyMouseEncoderOption.SkipsSameCell)]
    [InlineData("GhosttySelectionGestureEventOption", "VIEWPORT", (int)GhosttyGestureEventOption.Viewport)]
    [InlineData("GhosttyKey", "PAUSE", (int)GhosttyKey.Pause)]
    public void NumbersAreTheSame(string type, string name, int number)
    {
        Assert.Equal((int)Types()[type]!["values"]![name]!, number);
    }
}
