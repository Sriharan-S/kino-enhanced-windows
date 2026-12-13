using Kino.Core.Chat;
using Kino.Core.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Kino;

/// <summary>
/// Display model for one chat line (x:Bind source; owner redesign 2026-12-13). A message that starts a group
/// (<see cref="ChatGroups"/>) has the sender's initial in their colour (<see cref="ChatColors"/>, as on the pop-ups and
/// every Kino), their name and the time; the rest of the group only their text or GIF. A system notice is one small line.
/// Animated GIFs play via BitmapImage, in a box of their own shape (at most 220 × 160).
/// </summary>
public sealed class ChatRow
{
    public const double GifMaxWidth = 220, GifMaxHeight = 160;

    public ChatRow(ChatMessage message, Brush nameBrush, bool continuation)
    {
        Message = message;
        bool system = message.IsSystem;
        Name = message.Name ?? "";
        string clock = DateTimeOffset.FromUnixTimeMilliseconds((long)message.At).ToLocalTime().ToString("HH:mm");
        Time = system ? $"  · {clock}" : $"  {clock}";
        NameBrush = nameBrush;
        var (r, g, b) = ChatColors.Of(message.From);
        AvatarBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, r, g, b));
        Initial = ChatColors.Initial(message.Name);
        HeaderVisibility = system || continuation ? Visibility.Collapsed : Visibility.Visible;
        SystemVisibility = system ? Visibility.Visible : Visibility.Collapsed;
        MessageVisibility = system ? Visibility.Collapsed : Visibility.Visible;
        RowPadding = system ? new Thickness(0, 6, 0, 6) : continuation ? new Thickness(0, 1, 0, 2) : new Thickness(0, 8, 0, 2);
        Text = message.Text ?? "";
        TextVisibility = !system && Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (message.Gif is { } gif && Uri.TryCreate(gif.Url, UriKind.Absolute, out var uri))
        {
            (GifWidth, GifHeight) = Fit(gif.Width, gif.Height, GifMaxWidth, GifMaxHeight);
            GifSource = new BitmapImage(uri);
            GifVisibility = Visibility.Visible;
        }
        AccessibleName = system ? Text
            : $"{Name}{(continuation ? "" : $" at {clock}")}: {(message.Gif is not null ? "a GIF" : Text)}";
    }

    public ChatMessage Message { get; }
    public string Name { get; }
    public string Time { get; }
    public Brush NameBrush { get; }
    public Brush AvatarBrush { get; }
    public string Initial { get; }
    public Visibility HeaderVisibility { get; }
    public Visibility SystemVisibility { get; }
    public Visibility MessageVisibility { get; }
    public Thickness RowPadding { get; }
    public string Text { get; }
    public Visibility TextVisibility { get; }
    public ImageSource? GifSource { get; }
    public double GifWidth { get; } = GifMaxWidth;
    public double GifHeight { get; } = 120;
    public Visibility GifVisibility { get; } = Visibility.Collapsed;
    public string AccessibleName { get; }

    /// <summary>What a screen reader says for the list item.</summary>
    public override string ToString() => AccessibleName;

    /// <summary>A size of the GIF's own shape within <paramref name="maxW"/> × <paramref name="maxH"/>, or the box when unknown.</summary>
    public static (double Width, double Height) Fit(int? width, int? height, double maxW, double maxH)
    {
        if (width is not > 0 || height is not > 0) return (maxW, Math.Round(maxW * 0.75));
        double scale = Math.Min(maxW / width.Value, maxH / height.Value);
        return (Math.Round(width.Value * scale), Math.Round(height.Value * scale));
    }
}

/// <summary>One GIF search result in the picker (x:Bind source): a tile of the GIF's own shape, <see cref="Width"/> wide.</summary>
public sealed class GifTile
{
    public GifTile(GifResult result, double width)
    {
        Gif = result.Gif;
        Width = width;
        Height = Math.Round(width * 0.75); // one height per row; the picture keeps its shape inside
        Title = string.IsNullOrWhiteSpace(result.Gif.Title) ? "GIF" : result.Gif.Title;
        Preview = new BitmapImage(new Uri(result.PreviewUrl));
    }

    public Gif Gif { get; }
    public double Width { get; }
    public double Height { get; }
    public string Title { get; }
    public ImageSource Preview { get; }
}
