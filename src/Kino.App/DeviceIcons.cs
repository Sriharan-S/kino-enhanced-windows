namespace Kino;

/// <summary>
/// The small monochrome platform icons the web shows before a viewer's name (C-10.3; web <c>Viewers.tsx</c>
/// <c>DeviceIcon</c>, the same paths), as XAML path markup on a 16 × 16 grid (converted with tools/make-icons.mjs'
/// <c>toXaml</c>). The platform's name is the icon's accessible name and tooltip.
/// </summary>
public static class DeviceIcons
{
    public const string Windows = "F1 M 1,2.5 L 6.5,1.7 L 6.5,7.3 L 1,7.3 Z M 7.5,1.6 L 15,0.5 L 15,7.3 L 7.5,7.3 Z M 1,8.7 L 6.5,8.7 L 6.5,14.3 L 1,13.5 Z M 7.5,8.7 L 15,8.7 L 15,15.5 L 7.5,14.4 Z";
    public const string Android = "F1 M 4.6,5.4 L 11.4,5.4 L 11.4,11.5 A 0.9,0.9 0 0 1 10.5,12.4 L 10,12.4 L 10,14.4 A 0.9,0.9 0 0 1 8.2,14.4 L 8.2,12.4 L 7.8,12.4 L 7.8,14.4 A 0.9,0.9 0 0 1 6,14.4 L 6,12.4 L 5.5,12.4 A 0.9,0.9 0 0 1 4.6,11.5 Z M 3,5.6 A 0.8,0.8 0 0 1 4.6,5.6 L 4.6,9.4 A 0.8,0.8 0 0 1 3,9.4 Z M 12.4,5.6 A 0.8,0.8 0 0 1 14,5.6 L 14,9.4 A 0.8,0.8 0 0 1 12.4,9.4 Z M 4.7,4.8 A 3.4,3.4 0 0 1 11.3,4.8 Z";
    public const string Linux = "F1 M 8,1 C 9.7,1 10.6,2.4 10.6,4.2 C 10.6,5.2 10.9,5.8 11.5,6.7 C 12.3,7.9 13.1,9.3 13.1,11 C 13.1,11.5 13,11.9 12.7,12.2 L 13.6,13.3 C 13.9,13.7 13.6,14.2 13.1,14.2 L 10.6,14.2 A 2.7,2.7 0 0 1 5.4,14.2 L 2.9,14.2 C 2.4,14.2 2.1,13.7 2.4,13.3 L 3.3,12.2 C 3,11.9 2.9,11.5 2.9,11 C 2.9,9.3 3.7,7.9 4.5,6.7 C 5.1,5.8 5.4,5.2 5.4,4.2 C 5.4,2.4 6.3,1 8,1 Z M 7,4.2 A 0.6,0.6 0 1 0 7,5.4 A 0.6,0.6 0 0 0 7,4.2 Z M 9,4.2 A 0.6,0.6 0 1 0 9,5.4 A 0.6,0.6 0 0 0 9,4.2 Z";
    public const string Web = "F1 M 8,1 A 7,7 0 1 0 8,15 A 7,7 0 0 0 8,1 Z M 12.9,7.3 L 10.6,7.3 A 11,11 0 0 0 9.8,3.4 A 5.6,5.6 0 0 1 12.9,7.3 Z M 8,2.5 C 8.6,3.3 9.1,4.9 9.2,7.3 L 6.8,7.3 C 6.9,4.9 7.4,3.3 8,2.5 Z M 6.2,3.4 A 11,11 0 0 0 5.4,7.3 L 3.1,7.3 A 5.6,5.6 0 0 1 6.2,3.4 Z M 3.1,8.7 L 5.4,8.7 C 5.5,10.2 5.8,11.6 6.2,12.6 A 5.6,5.6 0 0 1 3.1,8.7 Z M 8,13.5 C 7.4,12.7 6.9,11.1 6.8,8.7 L 9.2,8.7 C 9.1,11.1 8.6,12.7 8,13.5 Z M 9.8,12.6 C 10.2,11.6 10.5,10.2 10.6,8.7 L 12.9,8.7 A 5.6,5.6 0 0 1 9.8,12.6 Z";

    /// <summary>The icon for a <c>device</c> value, or null for one Kino doesn't know (it is then named as text).</summary>
    public static string? For(string? device) => device switch
    {
        "windows" => Windows,
        "android" => Android,
        "linux" => Linux,
        "web" => Web,
        _ => null,
    };

    /// <summary>"Windows", "Linux", "Android", "Web browser" (as the web), else the value as sent with a capital.</summary>
    public static string Name(string device) => device switch
    {
        "windows" => "Windows",
        "linux" => "Linux",
        "android" => "Android",
        "web" => "Web browser",
        "" => "",
        _ => char.ToUpperInvariant(device[0]) + device[1..],
    };
}
