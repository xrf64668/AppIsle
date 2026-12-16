using AppIsle.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;
using Windows.Foundation;
using Windows.UI.ViewManagement;

namespace AppIsle;

public sealed partial class MainWindow
{
    TileDrag? tileDrag;

    // Keep hit targets stationary. Only the actual tile visuals move, never the input surface.
    sealed class TileDrag
    {
        sealed class Motion
        {
            public readonly CompositeTransform Transform = new();
            public TileSpring X, Y;
        }

        readonly MainWindow host;
        readonly Grid grid;
        readonly List<Button> buttons;
        readonly List<Tile> tiles;
        readonly Dictionary<string,Entry> entries;
        readonly Motion[] motions;
        readonly double pitch;
        readonly Border slot;
        readonly bool animate = new UISettings().AnimationsEnabled;
        TileDragLayout? layout;
        Border? capture;
        uint pointer;
        Point origin, cursor;
        double scrollOrigin;
        long lastFrame, releasedAt;
        bool moving, settling;
        TileSpring lift;
        string hint = "";

        public TileDrag(MainWindow host, Grid grid, List<Button> buttons, List<Tile> tiles,
            Dictionary<string,Entry> entries, double pitch)
        {
            this.host = host;
            this.grid = grid;
            this.buttons = buttons;
            this.tiles = tiles;
            this.entries = entries;
            this.pitch = pitch;
            motions = new Motion[tiles.Count];
            slot = new Border
            {
                IsHitTestVisible = false, Background = Ink("408EFA", 25), BorderBrush = Ink("408EFA", 125),
                BorderThickness = new(1.5), Visibility = Visibility.Collapsed
            };
            grid.Children.Insert(0, slot);
            for (int i = 0; i < tiles.Count; i++)
            {
                int index = i;
                var button = buttons[i];
                motions[i] = new Motion();
                button.RenderTransformOrigin = new(.5,.5);
                button.RenderTransform = motions[i].Transform;
                var surface = new Border
                {
                    Background = Clear, CornerRadius = button.CornerRadius, ContextFlyout = button.ContextFlyout,
                    ManipulationMode = host.editing ? ManipulationModes.None : ManipulationModes.System
                };
                Grid.SetColumn(surface, Grid.GetColumn(button));
                Grid.SetRow(surface, Grid.GetRow(button));
                Grid.SetColumnSpan(surface, Grid.GetColumnSpan(button));
                Grid.SetRowSpan(surface, Grid.GetRowSpan(button));
                surface.PointerEntered += (_, _) => { if (layout == null) surface.Background = Ink("569EF8", 20); };
                surface.PointerExited += (_, _) => surface.Background = Clear;
                surface.PointerPressed += (_, e) =>
                {
                    var point = e.GetCurrentPoint(grid);
                    if (layout != null || !point.Properties.IsLeftButtonPressed || !surface.CapturePointer(e.Pointer)) return;
                    pointer = e.Pointer.PointerId;
                    capture = surface;
                    surface.Background = Clear;
                    Begin(index, point.Position);
                    _ = LiftAfterHold(layout!);
                    e.Handled = true;
                };
                surface.PointerMoved += (_, e) =>
                {
                    if (capture != surface || pointer != e.Pointer.PointerId) return;
                    Move(e.GetCurrentPoint(grid).Position);
                    e.Handled = true;
                };
                surface.PointerReleased += (_, e) =>
                {
                    if (capture != surface || pointer != e.Pointer.PointerId) return;
                    var point = e.GetCurrentPoint(grid).Position;
                    var viewport = e.GetCurrentPoint(host.Viewer).Position;
                    e.Handled = true;
                    Move(point);
                    End(point.X >= 0 && point.X <= grid.ActualWidth &&
                        viewport.Y >= 0 && viewport.Y <= host.Viewer.ActualHeight);
                };
                surface.PointerCanceled += Lost;
                surface.PointerCaptureLost += Lost;
                grid.Children.Add(surface);
            }
        }

        void Lost(object sender, PointerRoutedEventArgs e)
        {
            if (ReferenceEquals(capture, sender) && pointer == e.Pointer.PointerId) Cancel();
        }

        void Release()
        {
            var surface = capture;
            capture = null;
            surface?.ReleasePointerCaptures();
        }

        public Point CenterOf(int index)
        {
            var button = buttons[index];
            return new((Grid.GetColumn(button) + Grid.GetColumnSpan(button) / 2.0) * pitch - grid.ColumnSpacing / 2,
                (Grid.GetRow(button) + Grid.GetRowSpan(button) / 2.0) * pitch - grid.RowSpacing / 2);
        }

        public void Begin(int source, Point point)
        {
            layout = new TileDragLayout(tiles.Select(t => t.Size).ToArray(), grid.ColumnDefinitions.Count, source);
            origin = cursor = point;
            scrollOrigin = host.Viewer.VerticalOffset;
            hint = host.Foot.Text;
        }

        async Task LiftAfterHold(TileDragLayout pressed)
        {
            await Task.Delay(host.editing ? 160 : 350);
            if (layout == pressed && !moving && capture != null) Lift();
        }

        void Lift()
        {
            moving = true;
            int index = layout!.Source;
            var card = buttons[index];
            foreach (var other in buttons) if (other != card) other.BorderBrush = Clear;
            if (host.model.Selected?.Key != tiles[index].Key && host.details)
            {
                host.Panel.Children.Clear();
                host.RenderInspector(entries[tiles[index].Key], tiles[index], tiles);
            }
            Canvas.SetZIndex(card, 10);
            card.Shadow = new ThemeShadow();
            if (!animate) card.Translation = new(0, 0, 30);
            // Opaque version of the pastel surface prevents icons underneath showing through.
            var color = Ink(TileColor(tiles[index].Color)).Color;
            double alpha = host.Dark ? .35 : .23;
            byte Mix(byte channel) => (byte)Math.Round(channel * alpha + (host.Dark ? 34 : 255) * (1 - alpha));
            card.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, Mix(color.R), Mix(color.G), Mix(color.B)));
            card.BorderBrush = host.Blue;
            slot.CornerRadius = card.CornerRadius;
            slot.Visibility = Visibility.Visible;
            ShowSlot();
            host.Foot.Text = "松开放置磁贴，按 Esc 取消";
            lastFrame = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += Frame;
        }

        void ShowSlot()
        {
            var cell = layout!.Positions[layout.Source];
            Grid.SetColumn(slot, cell.X);
            Grid.SetRow(slot, cell.Y);
            Grid.SetColumnSpan(slot, cell.Width);
            Grid.SetRowSpan(slot, cell.Height);
            var rows = layout.Positions.Max(c => c.Y + c.Height);
            while (grid.RowDefinitions.Count < rows)
                grid.RowDefinitions.Add(new() { Height = new GridLength(pitch - grid.RowSpacing) });
        }

        public void Move(Point point)
        {
            if (layout == null || settling) return;
            cursor = point;
            scrollOrigin = host.Viewer.VerticalOffset;
            double dx = point.X - origin.X, dy = point.Y - origin.Y;
            if (!moving)
            {
                if (dx * dx + dy * dy < 25) return;
                Lift();
            }
            // Follow the pointer synchronously, including its original grab offset.
            var held = motions[layout.Source];
            held.X.Snap(dx);
            held.Y.Snap(dy);
            held.Transform.TranslateX = dx;
            held.Transform.TranslateY = dy - lift.Value * 4;
            if (layout.PointAt((point.X + grid.ColumnSpacing / 2) / pitch, (point.Y + grid.RowSpacing / 2) / pitch))
                ShowSlot();
        }

        public bool Cancel()
        {
            if (layout == null || settling) return false;
            End(false);
            return true;
        }

        public void End(bool accept)
        {
            if (layout == null || settling) return;
            Release();
            int index = layout.Source;
            var tile = tiles[index];
            if (!moving)
            {
                layout = null;
                if (accept) host.Try(() => host.ActivateTile(entries[tile.Key]));
                return;
            }
            settling = true;
            releasedAt = Stopwatch.GetTimestamp();
            if (accept)
            {
                host.model.Selected = entries[tile.Key];
                if (host.Space.MoveVisible(tile.Key, tiles[layout.Target].Key, tiles)) host.Save();
            }
            else
            {
                var old = layout.Original[index];
                layout.PointAt(old.X + .5, old.Y + .5);
                ShowSlot();
            }
            host.Foot.Text = hint;
        }

        void Scroll(double seconds)
        {
            var viewer = host.Viewer;
            if (viewer.ScrollableHeight <= 0) return;
            double delta = viewer.VerticalOffset - scrollOrigin;
            if (Math.Abs(delta) > .01) Move(new(cursor.X, cursor.Y + delta));
            var point = grid.TransformToVisual(viewer).TransformPoint(cursor);
            if (point.X < 0 || point.X > viewer.ActualWidth || point.Y < 0 || point.Y > viewer.ActualHeight) return;
            const double edge = 44;
            double speed = Math.Clamp((point.Y - viewer.ActualHeight + edge) / edge, 0, 1)
                         - Math.Clamp((edge - point.Y) / edge, 0, 1);
            if (speed == 0) return;
            var offset = Math.Clamp(viewer.VerticalOffset + speed * 620 * Math.Min(seconds, .04), 0, viewer.ScrollableHeight);
            if (Math.Abs(offset - viewer.VerticalOffset) > .1) viewer.ChangeView(null, offset, null, true);
        }

        void Frame(object? sender, object args)
        {
            if (layout == null || !moving) return;
            long now = Stopwatch.GetTimestamp();
            double seconds = Stopwatch.GetElapsedTime(lastFrame, now).TotalSeconds;
            lastFrame = now;
            if (!settling) Scroll(seconds);
            if (animate) lift.Advance(settling ? 0 : 1, seconds);
            for (int i = 0; i < motions.Length; i++)
            {
                var motion = motions[i];
                bool held = i == layout.Source;
                if (!held || settling)
                {
                    var from = layout.Original[i];
                    var to = layout.Positions[i];
                    double dx = (to.X - from.X) * pitch, dy = (to.Y - from.Y) * pitch;
                    if (!held && from == to && motion.X.Value == 0 && motion.Y.Value == 0) continue;
                    if (animate) { motion.X.Advance(dx, seconds); motion.Y.Advance(dy, seconds); }
                    else { motion.X.Snap(dx); motion.Y.Snap(dy); }
                }
                var transform = motion.Transform;
                transform.TranslateX = motion.X.Value;
                transform.TranslateY = motion.Y.Value - (held ? lift.Value * 4 : 0);
                if (held)
                {
                    if (animate) buttons[i].Translation = new(0, 0, (float)(36 * lift.Value));
                    transform.ScaleX = transform.ScaleY = 1 + lift.Value * .055;
                    transform.Rotation = -1.2 * lift.Value;
                }
            }
            if (settling && (!animate || Stopwatch.GetElapsedTime(releasedAt, now).TotalMilliseconds >= 240))
                host.RenderContent(false);
        }

        public void Detach()
        {
            CompositionTarget.Rendering -= Frame;
            layout = null;
            Release();
        }
    }
}
