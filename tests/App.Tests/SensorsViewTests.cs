using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HardwareMonitor.Core;

namespace HardwareMonitor.App.Tests;

public class SensorsViewTests
{
    [Fact]
    public void Groups_open_and_close_with_the_keys_of_a_tree() => ChartControlTests.OnWpfThread(() =>
    {
        // The view looks for its styles in the application, and there can only be one per test run.
        ResourceDictionary styles = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }.Resources;
        foreach (string theme in (string[])["Dark", "Controls"])
            styles.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/HardwareMonitor;component/Themes/{theme}.xaml", UriKind.Relative) });
        string file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.json");
        var window = new Window { Left = -20000, Top = 0, Width = 1100, Height = 700, ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
        try
        {
            var pc = new Replayed(Replayed.Full);
            using var monitor = new SensorMonitor(new ReplaySensorSource(Recording.Load(Path.Combine(AppContext.BaseDirectory, "fixtures", $"{Replayed.Full}.json"))), new Settings());
            var preferences = new Preferences(monitor, new SettingsStore(file));
            var view = new SensorsView();
            window.Content = view;
            window.SetResourceReference(Window.BackgroundProperty, "Surface");
            window.SetResourceReference(Window.ForegroundProperty, "Ink");
            view.Connect(pc.History, preferences);
            view.Update(pc.Snapshot, TimeSpan.FromSeconds(10));
            Assert.Equal("Avg 10 sec", ((TextBlock)view.FindName("AverageTitle")).Text);
            window.Show();
            var list = (ListBox)view.FindName("Rows");

            void Wait() => window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            GroupHeader Header(int i) => (GroupHeader)list.Items[i];
            void Press(object item, Key key)
            {
                list.ScrollIntoView(item);
                Wait();
                var container = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(item);
                container.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                Wait();
            }
            void Click(string name) { ((Button)view.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Wait(); }

            Wait();
            GroupHeader device = Header(0), kind = Header(1);
            object row = list.Items[2];
            Press(row, Key.Left);
            Assert.Same(kind, list.SelectedItem);
            Press(kind, Key.Left);
            Assert.False(kind.IsExpanded);
            Press(kind, Key.Left);
            Assert.Same(device, list.SelectedItem);
            Press(device, Key.Enter);
            Assert.False(device.IsExpanded);
            Assert.Contains("Cpu/Intel Core i9-9900K", preferences.Current.Collapsed);
            Press(device, Key.Right);
            Assert.Equal((true, false), (device.IsExpanded, kind.IsExpanded));
            Press(kind, Key.Space);
            Assert.True(kind.IsExpanded);

            Click("CollapseAll");
            Assert.All(list.Items.Cast<object>(), i => Assert.False(Assert.IsType<GroupHeader>(i).IsExpanded));
            ((TextBox)view.FindName("SearchBox")).Text = "core temperature";
            Wait();
            Assert.False(((Button)view.FindName("CollapseAll")).IsEnabled);
            Press(device, Key.Enter);
            Assert.True(device.IsExpanded);
            Picture("search");
            ((TextBox)view.FindName("SearchBox")).Text = "";
            Wait();
            Assert.False(device.IsExpanded);
            Picture("closed");
            Click("ExpandAll");
            Assert.Empty(preferences.Current.Collapsed);
            Assert.Same(row, list.Items[2]);
            Picture("open");

            var log = new LogSwitch(monitor, new SensorLog(Path.Combine(Path.GetTempPath(), "never-written")), window.Dispatcher);
            view.Connect(log);
            var logButton = (System.Windows.Controls.Primitives.ToggleButton)view.FindName("LogToggle");
            logButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal((true, "Stop log"), (log.IsOn, logButton.Content));
            logButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal((false, "Start log"), (log.IsOn, logButton.Content));

            FansPage();

            void FansPage()
            {
                var fans = new FansView();
                window.Content = fans;
                fans.Connect(pc.History, new Access(true, true), preferences);
                fans.Update(FanListTests.WithFans(pc));
                Wait();
                Assert.Empty(preferences.Current.Fans); // Showing the page chooses nothing.
                FrameworkElement Row(int i) => (FrameworkElement)((ItemsControl)fans.FindName("Rows")).ItemContainerGenerator.ContainerFromIndex(i);
                RadioButton[] Modes(int i) => [.. Below<RadioButton>(Row(i))];
                Assert.True(Modes(3)[0].IsChecked);
                Modes(3)[1].SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, true);
                Assert.Equal(100, preferences.Current.Fans[FanListTests.Fan5]);
                Wait();
                Assert.Equal((false, true), (Modes(3)[0].IsChecked, Modes(3)[1].IsChecked));

                Slider slider = Below<Slider>(Row(3)).Single();
                foreach (int percent in (int[])[90, 75, 60]) slider.Value = percent;
                Assert.Equal(100, preferences.Current.Fans[FanListTests.Fan5]); // Not while it moves.
                fans.Update(FanListTests.WithFans(pc));
                Assert.Equal(60, slider.Value);
                var rest = new DispatcherFrame();
                var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(600), DispatcherPriority.Background, (_, _) => rest.Continue = false, window.Dispatcher);
                Dispatcher.PushFrame(rest);
                timer.Stop();
                Assert.Equal(60, preferences.Current.Fans[FanListTests.Fan5]);
                fans.Update(FanListTests.WithFans(pc, new FanState(FanListTests.Fan5, FanMode.Paused, 60, FanReason.TooHot)));
                Wait();
                Picture("fans");
                var all = (Button)fans.FindName("AllFans");
                Assert.Equal("Set all to max", all.Content); // One fan is fixed, but not at full speed.
                all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(5, preferences.Current.Fans.Count); // Not the connectors without a fan.
                Assert.All(preferences.Current.Fans.Values, p => Assert.Equal(100, p));
                Assert.Equal((100, "Set all to automatic"), (slider.Value, all.Content));
                Wait();
                Picture("fans-max");
                all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal("Set all to max", all.Content);
                Assert.Empty(preferences.Current.Fans);
                Wait();
                Assert.Equal((true, false), (Modes(3)[0].IsChecked, Modes(3)[1].IsChecked));
                Modes(3)[1].SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, true);
                Modes(3)[0].SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, true);
                Assert.Empty(preferences.Current.Fans);
            }

            static IEnumerable<T> Below<T>(DependencyObject at) where T : DependencyObject
            {
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(at); i++)
                {
                    DependencyObject child = VisualTreeHelper.GetChild(at, i);
                    if (child is T match) yield return match;
                    foreach (T deeper in Below<T>(child)) yield return deeper;
                }
            }

            void Picture(string name)
            {
                if (Environment.GetEnvironmentVariable("SHEET") is not { } folder) return;
                var b = new RenderTargetBitmap(1100, 700, 96, 96, PixelFormats.Pbgra32); b.Render(window);
                var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b)); using var f = File.Create(Path.Combine(folder, $"v-{name}.png")); e.Save(f);
            }
        }
        finally
        {
            window.Close();
            File.Delete(file);
        }
    });
}
