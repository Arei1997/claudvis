using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace ClaudeBuddy
{
    // A ring with a label that shows the user where something is. Clicks go straight through it.
    public class Pointer : Window
    {
        const double Ring = 64;
        readonly Ellipse ring = new Ellipse { Width = Ring, Height = Ring, StrokeThickness = 5, RenderTransformOrigin = new Point(0.5, 0.5) };
        readonly TextBlock label = new TextBlock { FontFamily = new FontFamily("Segoe UI"), FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
        readonly Border tag;
        readonly StackPanel stack = new StackPanel { Margin = new Thickness(16) }; // Room for the ring to pulse.
        readonly DispatcherTimer hide = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };

        public Pointer()
        {
            Title = "Claude Buddy pointer";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            IsHitTestVisible = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.Manual;

            var orange = new SolidColorBrush(Color.FromRgb(0xE8, 0x6A, 0x3C));
            ring.Stroke = orange;
            ring.RenderTransform = new ScaleTransform(1, 1);
            tag = new Border { Background = new SolidColorBrush(Color.FromRgb(0xB4, 0x4F, 0x2F)), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 4, 10, 6), Child = label, HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(ring);
            stack.Children.Add(tag);
            Content = stack;
            hide.Tick += delegate { Clear(); };
            SourceInitialized += delegate
            {
                IntPtr h = new WindowInteropHelper(this).Handle;
                SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x80 | 0x20 | 0x08000000); // Tool window, click-through, never takes focus.
            };
        }

        // The spot and the screen it's on are in pixels.
        public void PointAt(System.Drawing.Point spot, System.Drawing.Rectangle screen, string text)
        {
            label.Text = text;
            label.MaxWidth = 320;
            tag.Margin = new Thickness();
            tag.Visibility = text == "" ? Visibility.Collapsed : Visibility.Visible;
            Left = Top = -20000;
            Show();
            UpdateLayout();
            Matrix toUnits = PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice;
            Point at = toUnits.Transform(new Point(spot.X, spot.Y));
            Rect all = new Rect(toUnits.Transform(new Point(screen.Left, screen.Top)), toUnits.Transform(new Point(screen.Right, screen.Bottom)));
            // The ring stays on the spot, so near an edge the label moves to the side with room.
            ring.HorizontalAlignment = tag.HorizontalAlignment = at.X - ActualWidth / 2 < all.Left ? HorizontalAlignment.Left
                : at.X + ActualWidth / 2 > all.Right ? HorizontalAlignment.Right : HorizontalAlignment.Center;
            // In a corner part of the ring is off the screen, but the label shouldn't be.
            tag.Margin = new Thickness(Math.Max(0, all.Left + Ring / 2 + 4 - at.X), 0, Math.Max(0, at.X + Ring / 2 + 4 - all.Right), 0);
            stack.Children.Clear();
            bool above = at.Y + ActualHeight - Ring / 2 > all.Bottom;
            stack.Children.Add(above ? (UIElement)tag : ring);
            stack.Children.Add(above ? (UIElement)ring : tag);
            UpdateLayout();
            ring.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null); // A pulse still running would throw off the middle.
            ring.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            Point middle = ring.TranslatePoint(new Point(Ring / 2, Ring / 2), this);
            Left = at.X - middle.X;
            Top = at.Y - middle.Y;
            if (SystemParameters.ClientAreaAnimation)
            {
                var pulse = new DoubleAnimation(1.4, 1, TimeSpan.FromSeconds(0.45)) { RepeatBehavior = new RepeatBehavior(3) };
                ring.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
                ring.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
            }
            hide.Stop();
            hide.Start();
        }

        public void Clear()
        {
            hide.Stop();
            Hide();
        }

        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int index, int value);
    }
}
