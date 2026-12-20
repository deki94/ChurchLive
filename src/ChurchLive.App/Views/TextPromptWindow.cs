using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace ChurchLive.App.Views;

/// <summary>Small "enter a name" dialog. Returns the text, or null on cancel.</summary>
public sealed class TextPromptWindow : Window
{
    public TextPromptWindow(string title, string label, string value)
    {
        Title = title;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        if (Application.Current?.TryFindResource("BgBrush", out var bg) == true && bg is Avalonia.Media.IBrush brush) Background = brush;

        var box = new TextBox { Text = value, Classes = { "field" }, Margin = new Thickness(0, 6, 0, 12) };
        var ok = new Button { Content = "Save", MinWidth = 90, IsDefault = true, Classes = { "flat", "mix" } };
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true, Margin = new Thickness(0, 0, 8, 0), Classes = { "flat" } };
        ok.Click += (_, _) => Close(box.Text ?? "");
        cancel.Click += (_, _) => Close(null);

        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Children =
            {
                new TextBlock { Text = label, Classes = { "muted" } },
                box,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok } },
            },
        };
        Opened += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
    }
}
