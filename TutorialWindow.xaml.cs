using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Launcher;

/// <summary>A short walk-through of the basics, shown the first time someone opens the Launcher.</summary>
public partial class TutorialWindow : Window
{
    public sealed record Tip(string Glyph, string Text);
    sealed record Step(string Icon, string Title, string Body, Tip[] Tips);

    readonly Step[] steps;
    int index;

    public TutorialWindow(string hotkey)
    {
        InitializeComponent();

        steps = new[]
        {
            new Step("", "Welcome to EDASH",
                "Your programs, games and websites in one place, ready whenever you need them.",
                new[]
                {
                    new Tip("", $"Press {hotkey} from anywhere to open quick search: type a few letters and press Enter."),
                    new Tip("", "Closing the window keeps it running in the tray, next to the clock."),
                }),
            new Step("", "Add your programs",
                "Bring in anything you open often: programs, games, folders and websites. New ones land in a Recently Added group until you move them.",
                new[]
                {
                    new Tip("", "Click Add program in the sidebar and tick apps from the list: installed apps, your Steam, Epic and Riot games, or whatever's open right now."),
                    new Tip("", "Or drag files onto the window, copy a file or web address and press Ctrl+V, or right-click it in File Explorer and choose Add to EDASH."),
                    new Tip("", "Right-click a tile to edit it, give it a picture or colour, or run it as administrator."),
                }),
            new Step("", "Keep things in groups",
                "Groups such as Games or Work appear as islands on your board.",
                new[]
                {
                    new Tip("", "Right-click an empty spot and choose New group."),
                    new Tip("", "Drag a tile onto a group to move it there, or onto empty space to give it a spot of its own on the board."),
                    new Tip("", "Click the play button on a group to open everything in it at once."),
                }),
            new Step("", "Arrange your board",
                "Put everything exactly where you want it. There's no fixed grid.",
                new[]
                {
                    new Tip("", "Drag a card to move it, and drag its bottom corner to resize it."),
                    new Tip("", "Drag empty space to look around. Hold Ctrl and scroll to zoom."),
                    new Tip("", "Happy with it? Click the lock at the top so nothing moves by accident."),
                    new Tip("", "Click + next to Home to add pages, such as one for gaming and one for work."),
                }),
            new Step("", "Add widgets",
                "Widgets keep useful information on your board alongside your programs.",
                new[]
                {
                    new Tip("", "Right-click an empty spot and choose Add widget."),
                    new Tip("", "Pick from a clock, calendar, timer, most visited sites, weather, media controls, hardware monitor, network speed, disk space, volume mixer, notes, to-do list, clipboard history, Steam friends and your Discord call. You can also make your own with a little HTML."),
                    new Tip("", "Right-click a widget for its own options."),
                }),
            new Step("", "Find anything fast",
                "No need to click around. Just start typing.",
                new[]
                {
                    new Tip("", "Typing anywhere searches all your programs. Press Enter to open the first match."),
                    new Tip("", "Press Esc to clear the search. Press it again to hide EDASH."),
                    new Tip("\uE7F4", "A small bar under a tile means it's already open. Clicking it switches to that window; hold Shift to open another."),
                    new Tip("\uE765", "Give a program its own keyboard shortcut: right-click it, choose Edit, then Keyboard shortcut."),
                    new Tip("\uE774", "No match? Quick search offers a web search instead. Type yt, gh or w and a space first to search YouTube, GitHub or Wikipedia."),
                }),
            new Step("", "Make it yours",
                "Open Settings at the bottom of the sidebar to fine-tune everything.",
                new[]
                {
                    new Tip("", "Pick a colour scheme, including Glass, and any accent colour, or set your own background picture."),
                    new Tip("\uE753", "Your setup is backed up every day to OneDrive, so it's easy to restore on a new PC."),
                    new Tip("", "Start EDASH with Windows, or show a board on a second screen."),
                    new Tip("", "Updates install by themselves. You can see this tutorial again from Settings."),
                }),
        };

        foreach (var _ in steps)
            Dots.Children.Add(new Rectangle { Height = 6, RadiusX = 3, RadiusY = 3, Margin = new Thickness(0, 0, 6, 0) });

        Show(0, animate: false);
    }

    void Show(int i, bool animate = true)
    {
        index = Math.Clamp(i, 0, steps.Length - 1);
        var step = steps[index];

        StepIcon.Text = step.Icon;
        StepCounter.Text = $"STEP {index + 1} OF {steps.Length}";
        StepTitle.Text = step.Title;
        StepBody.Text = step.Body;
        StepTips.ItemsSource = step.Tips;

        BackButton.Visibility = index == 0 ? Visibility.Hidden : Visibility.Visible;
        NextButton.Content = index == steps.Length - 1 ? "Get started" : "Next";

        for (int d = 0; d < Dots.Children.Count; d++)
        {
            var dot = (Rectangle)Dots.Children[d];
            dot.Width = d == index ? 22 : 6;
            dot.Fill = (Brush)FindResource(d == index ? "AccentBrush" : "ThumbBrush");
        }

        if (animate)
        {
            // A quick fade so each step feels like a new page.
            StepIcon.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
            StepTitle.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
            StepBody.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)));
            StepTips.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)));
        }
    }

    void Next_Click(object sender, RoutedEventArgs e)
    {
        if (index == steps.Length - 1) DialogResult = true;
        else Show(index + 1);
    }

    void Back_Click(object sender, RoutedEventArgs e) => Show(index - 1);

    void Skip_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Right: if (index < steps.Length - 1) Show(index + 1); e.Handled = true; break;
            case Key.Left: if (index > 0) Show(index - 1); e.Handled = true; break;
            case Key.Escape: DialogResult = false; e.Handled = true; break;
        }
    }

    void Border_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
