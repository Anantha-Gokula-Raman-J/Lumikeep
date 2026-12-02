namespace Lumikeep.App.Theme;

/// <summary>Code access to the Astryx-derived tokens in Colors.xaml, with light/dark bindings.</summary>
public static class Tokens
{
    public static Color Res(string key) => Application.Current!.Resources.TryGetValue(key, out var v) && v is Color c ? c : Colors.Magenta;

    public static void Bind(BindableObject target, BindableProperty property, string role) =>
        target.SetAppThemeColor(property, Res("Light" + role), Res("Dark" + role));

    public static Color Brand => Res("Brand");
    /// <summary>The accent as text on the current theme (readable on light and dark surfaces).</summary>
    public static Color BrandText => Res(IsDark ? "DarkBrandText" : "LightBrandText");
    public static Color BrandAlt => Res("BrandAlt");
    public static Brush BrandGradient => (Brush)Application.Current!.Resources["BrandGradient"];

    public static bool IsDark => Application.Current?.RequestedTheme == AppTheme.Dark;
    public static Color TextPrimary => Res(IsDark ? "DarkTextPrimary" : "LightTextPrimary");
    public static Color TextSecondary => Res(IsDark ? "DarkTextSecondary" : "LightTextSecondary");

    public const double Space1 = 4, Space2 = 8, Space3 = 12, Space4 = 16, Space5 = 20, Space6 = 24, Space8 = 32;
}

/// <summary>Lumikeep's own 24×24 stroke icons (original artwork; no third-party icon set).</summary>
public static class Icons
{
    public const string Back = "M15 5 L8 12 L15 19";
    public const string Undo = "M9 7 L4 12 L9 17 M4 12 H14 A6 6 0 0 1 14 24";
    public const string UndoArc = "M9 6 L4 11 L9 16 M4 11 H15 A5 5 0 0 1 15 21 H11";
    public const string RedoArc = "M15 6 L20 11 L15 16 M20 11 H9 A5 5 0 0 0 9 21 H13";
    public const string Export = "M12 3 V15 M7 8 L12 3 L17 8 M4 14 V20 H20 V14";
    public const string Save = "M5 4 H16 L20 8 V20 H4 V4 Z M8 4 V9 H15 V4 M7 20 V14 H17 V20";
    public const string Sparkle = "M12 3 C13 9 15 11 21 12 C15 13 13 15 12 21 C11 15 9 13 3 12 C9 11 11 9 12 3 Z";
    public const string Sliders = "M4 7 H14 M18 7 H20 M16 5 V9 M4 17 H8 M12 17 H20 M10 15 V19";
    public const string Palette = "M12 3 A9 9 0 1 0 12 21 C13.5 21 13.5 19 12.8 18 C12 17 12.5 15.5 14 15.5 H17 A4 4 0 0 0 21 11.5 C21 7 17 3 12 3 Z M7.5 11 A1 1 0 1 0 7.49 11 M10 7.5 A1 1 0 1 0 9.99 7.5 M15 7.5 A1 1 0 1 0 14.99 7.5";
    public const string Crop = "M6 2 V18 H22 M2 6 H18 V22";
    public const string Wand = "M4 20 L15 9 M13 7 L17 11 M18 3 V6 M16.5 4.5 H19.5 M20 9 V11 M19 10 H21";
    public const string Text = "M5 6 V4 H19 V6 M12 4 V20 M9 20 H15";
    public const string Layers = "M12 3 L21 8 L12 13 L3 8 Z M3 13 L12 18 L21 13 M3 17 L12 22 L21 17";
    public const string Eye = "M2 12 C5 6 19 6 22 12 C19 18 5 18 2 12 Z M12 9 A3 3 0 1 1 11.99 9 Z";
    public const string EyeOff = "M3 3 L21 21 M10.5 6.2 C15 5.6 19.6 7.6 22 12 C21.2 13.5 20.2 14.7 19 15.6 M6.6 6.9 C4.6 8 3 9.8 2 12 C5 18 14 19.5 18 16.6";
    public const string Trash = "M4 7 H20 M9 7 V4 H15 V7 M6 7 L7 21 H17 L18 7 M10 11 V17 M14 11 V17";
    public const string Plus = "M12 5 V19 M5 12 H19";
    public const string Up = "M6 15 L12 9 L18 15";
    public const string Down = "M6 9 L12 15 L18 9";
    public const string Close = "M6 6 L18 18 M18 6 L6 18";
    public const string Send = "M4 12 L20 4 L14 20 L11 13 Z M11 13 L20 4";
    public const string Check = "M5 12 L10 17 L19 7";
    public const string Photo = "M3 5 H21 V19 H3 Z M3 16 L9 10 L14 15 L16 13 L21 18 M15.5 8.5 A1.5 1.5 0 1 1 15.49 8.5";
    public const string Camera = "M3 8 H7 L9 5 H15 L17 8 H21 V19 H3 Z M12 10 A3.5 3.5 0 1 1 11.99 10 Z";
    public const string Compare = "M12 3 V21 M4 5 H20 V19 H4 Z M12 5 L20 19";
    public const string Copy = "M8 8 H20 V20 H8 Z M4 16 V4 H16";
    public const string Shield = "M12 3 L20 6 V12 C20 16.5 16.5 20 12 21 C7.5 20 4 16.5 4 12 V6 Z M8.5 12 L11 14.5 L15.5 9.5";
    public const string Lock = "M6 11 H18 V21 H6 Z M8.5 11 V8 A3.5 3.5 0 0 1 15.5 8 V11";
    public const string Rotate = "M20 11 A8 8 0 1 0 17.6 17.6 M20 4 V11 H13";
    public const string Flip = "M12 3 V21 M9 6 L3 18 H9 Z M15 6 L21 18 H15 Z";
    public const string Info = "M12 3 A9 9 0 1 1 11.99 3 Z M12 11 V17 M12 7.5 V8";
    public const string Erase = "M16 4 L21 9 L11 19 H6 L3 16 Z M7 12 L13 18 M13 19 H21";
    public const string ZoomIn = "M10.5 4 A6.5 6.5 0 1 1 10.49 4 Z M15.5 15.5 L20 20 M7.5 10.5 H13.5 M10.5 7.5 V13.5";
    public const string ZoomOut = "M10.5 4 A6.5 6.5 0 1 1 10.49 4 Z M15.5 15.5 L20 20 M7.5 10.5 H13.5";
    public const string Settings = "M12 9 A3 3 0 1 1 11.99 9 Z M10 3 H14 L14.5 5.5 L16.6 6.7 L19 5.8 L21 9.2 L19.1 10.9 V13.1 L21 14.8 L19 18.2 L16.6 17.3 L14.5 18.5 L14 21 H10 L9.5 18.5 L7.4 17.3 L5 18.2 L3 14.8 L4.9 13.1 V10.9 L3 9.2 L5 5.8 L7.4 6.7 L9.5 5.5 Z";
    public const string ZoomFit = "M4 9 V4 H9 M15 4 H20 V9 M20 15 V20 H15 M9 20 H4 V15";
    /// <summary>Subject inside selection corners (Smart tools: cut-out, background, erase).</summary>
    public const string Cutout = "M4 8 V4 H8 M16 4 H20 V8 M20 16 V20 H16 M8 20 H4 V16 M12 7 A2.5 2.5 0 1 1 11.99 7 Z M7.5 17 C8.5 13 15.5 13 16.5 17";
}
