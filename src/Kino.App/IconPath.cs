using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace Kino;

/// <summary>
/// <c>&lt;PathIcon local:IconPath.Icon="Play" /&gt;</c> draws an icon from <see cref="Icons"/>; setting it again swaps the
/// icon (e.g. play ↔ pause). A geometry can't be shared between elements, so each use parses its own.
/// </summary>
public sealed class IconPath
{
    private IconPath() { }

    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached(
        "Icon", typeof(string), typeof(IconPath), new PropertyMetadata(null, OnIconChanged));

    public static string? GetIcon(DependencyObject o) => (string?)o.GetValue(IconProperty);

    public static void SetIcon(DependencyObject o, string? value) => o.SetValue(IconProperty, value);

    private static void OnIconChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PathIcon icon) icon.Data = e.NewValue is string name ? Geometry(Icons.Get(name)) : null;
    }

    /// <summary>Parses path markup into a new geometry.</summary>
    public static Geometry Geometry(string markup)
    {
        var holder = (Microsoft.UI.Xaml.Shapes.Path)XamlReader.Load(
            $"<Path xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Data=\"{markup}\" />");
        var g = holder.Data;
        holder.Data = null;
        return g;
    }

    /// <summary>An icon-only element for code-built content.</summary>
    public static PathIcon Create(string name)
    {
        var icon = new PathIcon();
        SetIcon(icon, name);
        return icon;
    }
}
