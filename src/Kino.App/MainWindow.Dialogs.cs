using Kino.Core.Ui;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Kino;

/// <summary>
/// Dialogs over the video (owner request 2026-12-12): invite and screen settings, roles, and confirmations used to be pages
/// that hid the video, only because XAML can't draw over the native video window. Now they are one windowed popup the size
/// of the window (<c>DialogPopup</c>): a flat scrim (black at 60 %, no blur) and a centred card. The video keeps playing,
/// dimmed, underneath. Esc or the close button closes it; Tab cycles inside the card (TabFocusNavigation="Cycle"); focus
/// goes back where it was. While one is open the other overlays (notices, toasts, chat pop-ups, reactions, the screen
/// glow) stay closed, since a windowed popup opened later would sit above it.
/// </summary>
public sealed partial class MainWindow
{
    private enum DialogKind { None, Screen, Roles, Confirm, Create }

    private DialogKind _dialog = DialogKind.None;
    private DependencyObject? _focusBeforeDialog;
    private TaskCompletionSource<bool>? _confirm;

    /// <summary>The overlays over the video may show: the video page, with no dialog over it.</summary>
    private bool OverlaysAllowed => _page == Page.Video && _dialog == DialogKind.None;

    private void OpenDialog(DialogKind kind, string title)
    {
        Kino.Core.Log.Info("ui", $"dialog: {kind}");
        if (Root.XamlRoot is null) return;
        bool wasOpen = _dialog != DialogKind.None;
        if (_dialog == DialogKind.Confirm && kind != DialogKind.Confirm) _confirm?.TrySetResult(false);
        _dialog = kind;
        DialogTitle.Text = title;
        ScreenBody.Visibility = kind == DialogKind.Screen ? Visibility.Visible : Visibility.Collapsed;
        RolesBody.Visibility = kind == DialogKind.Roles ? Visibility.Visible : Visibility.Collapsed;
        ConfirmBody.Visibility = kind == DialogKind.Confirm ? Visibility.Visible : Visibility.Collapsed;
        CreateBody.Visibility = kind == DialogKind.Create ? Visibility.Visible : Visibility.Collapsed;
        LayoutDialog();
        if (!wasOpen)
        {
            _focusBeforeDialog = FocusManager.GetFocusedElement(Root.XamlRoot) as DependencyObject;
            if (_fullscreen) ShowControls(); // the bars come up first (below the dialog) and stay while it's open (OnChromeTick)
            RefreshOverlays(); // first: the dialog must be the last windowed popup opened, so it is on top
            DialogPopup.XamlRoot = Root.XamlRoot;
            DialogPopup.IsOpen = true;
            DialogLayer.Opacity = Anim.Enabled ? 0 : 1;
            Anim.Fade(DialogLayer, 1, Motion.FastMs, Motion.Decelerate);
            Anim.PopIn(DialogCard, DialogScale);
        }
        DialogCard.UpdateLayout();
        // The body's first field (or button) takes the focus, so the keyboard starts inside the dialog.
        DependencyObject body = kind switch { DialogKind.Screen => ScreenBody, DialogKind.Roles => RolesBody, DialogKind.Create => CreateBody, _ => ConfirmBody };
        if (FocusManager.FindFirstFocusableElement(body) is Control first) first.Focus(FocusState.Programmatic);
        else DialogCloseButton.Focus(FocusState.Programmatic);
    }

    /// <summary>Closes the dialog: fades out, then gives the focus back and lets the overlays return.</summary>
    private void CloseDialog(bool immediate = false)
    {
        if (_dialog == DialogKind.None) return;
        _dialog = DialogKind.None;
        _confirm?.TrySetResult(false);
        _regenerateMenu?.Hide();
        if (_fullscreen) Activity(); // the bars' hide countdown starts again
        void Done()
        {
            if (_dialog != DialogKind.None) return; // another one opened meanwhile
            DialogPopup.IsOpen = false;
            ScreenBody.Visibility = RolesBody.Visibility = ConfirmBody.Visibility = CreateBody.Visibility = Visibility.Collapsed;
            RefreshOverlays();
            if (_focusBeforeDialog is Control c && c.XamlRoot is not null && c.IsLoaded) c.Focus(FocusState.Programmatic);
            else if (_page == Page.Video) FocusPlayer();
            _focusBeforeDialog = null;
        }
        if (immediate) Done();
        else Anim.Fade(DialogLayer, 0, Motion.FastMs, Motion.Accelerate, Done);
    }

    /// <summary>The scrim covers the whole window; the card is centred, at most the window's size less 24 on each side.</summary>
    private void LayoutDialog()
    {
        if (_dialog == DialogKind.None || Root.XamlRoot is null) return;
        double w = Root.ActualWidth, h = Root.ActualHeight;
        DialogLayer.Width = w;
        DialogLayer.Height = h;
        DialogPopup.HorizontalOffset = DialogPopup.VerticalOffset = 0;
        double maxW = Math.Max(280, w - 48), maxH = Math.Max(240, h - 48);
        (double width, double? height) = _dialog switch
        {
            DialogKind.Roles => (Math.Min(880, maxW), Math.Min(640, maxH)),
            DialogKind.Screen => (Math.Min(560, maxW), (double?)null),
            DialogKind.Create => (Math.Min(480, maxW), null),
            _ => (Math.Min(460, maxW), null),
        };
        DialogCard.Width = width;
        DialogCard.MaxHeight = maxH;
        if (height is double fixedHeight) DialogCard.Height = fixedHeight;
        else DialogCard.ClearValue(FrameworkElement.HeightProperty);
    }

    private void OnDialogCloseClick(object sender, RoutedEventArgs e) => CloseDialog();

    private void OnDialogKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape || e.Handled) return;
        e.Handled = true;
        CloseDialog();
    }

    /// <summary>Asks before something that can't be undone; true for <paramref name="yes"/>, false for Cancel, Esc or close.</summary>
    private Task<bool> ConfirmAsync(string title, string text, string yes)
    {
        _confirm?.TrySetResult(false);
        var tcs = new TaskCompletionSource<bool>();
        _confirm = tcs;
        ConfirmText.Text = text;
        ConfirmYesButton.Content = yes;
        OpenDialog(DialogKind.Confirm, title);
        ConfirmYesButton.Focus(FocusState.Programmatic);
        return tcs.Task;
    }

    private void OnConfirmYesClick(object sender, RoutedEventArgs e)
    {
        var tcs = _confirm;
        _confirm = null;
        CloseDialog();
        tcs?.TrySetResult(true);
    }

    /// <summary>
    /// Opens or closes the overlays over the video for the current page and dialog: the sync overlay, notices, toasts and
    /// chat pop-ups. Reactions in flight go when they can't show.
    /// </summary>
    private void RefreshOverlays()
    {
        bool on = OverlaysAllowed;
        UpdateOverlayPopup();
        UpdateBusy();
        if (!on) ClearReactions();
        ChatPopPopup.IsOpen = on && ChatPopStack.Children.Count > 0;
        if (!on)
        {
            NoticePopup.IsOpen = false;
            VolumePopup.IsOpen = false;
            StopGlow();
        }
        else if (_session is not null) RenderNotice();
        UpdateToasts();
    }
}
