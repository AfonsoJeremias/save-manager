using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Threading;
using Playnite.SDK;

namespace SaveManager.Fullscreen
{
    /// <summary>Uma linha do menu: ícone, texto, valor à direita e detalhes no painel lateral.</summary>
    public class MenuItemModel
    {
        public string Icon { get; set; } = "";
        public string Text { get; set; } = "";
        public string Value { get; set; } = "";
        public string Detail { get; set; } = "";
        public bool IsEnabled { get; set; } = true;
        public double RowOpacity => IsEnabled ? 1.0 : 0.45;
    }

    public enum MenuButton { A, X, Y }

    public class MenuResult
    {
        /// <summary>-1 quando o usuário volta (B / Esc).</summary>
        public int Index { get; set; } = -1;
        public MenuButton Button { get; set; } = MenuButton.A;
    }

    /// <summary>Textos dos prompts de botões do rodapé.</summary>
    public class MenuPrompts
    {
        public string A = "Select";
        public string B = "Back";
        public string X;
        public string Y;
        public string Page = "Page";
        public string Details = "";
    }

    /// <summary>
    /// UserControl do modo Fullscreen: cabeçalho, lista à esquerda, painel de detalhes à direita
    /// e rodapé com prompts dos botões. D-pad/analógico funcionam pelo Playnite; os botões
    /// (A/B/X/Y/LB/RB) são lidos diretamente via XInput, porque o Playnite não os repassa a janelas de extensões.
    /// </summary>
    public class FullscreenMenu : UserControl
    {
        private const string Layout = @"
<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
      xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Grid.Background>
    <LinearGradientBrush StartPoint='0,0' EndPoint='1,1'>
      <GradientStop Color='#FF0E1218' Offset='0'/>
      <GradientStop Color='#FF1A2233' Offset='1'/>
    </LinearGradientBrush>
  </Grid.Background>
  <Grid Margin='70,40,70,30'>
    <Grid.RowDefinitions>
      <RowDefinition Height='Auto'/><RowDefinition Height='*'/><RowDefinition Height='Auto'/>
    </Grid.RowDefinitions>

    <Grid Grid.Row='0' Margin='0,0,0,22'>
      <StackPanel>
        <TextBlock x:Name='Title' Foreground='White' FontSize='40' FontWeight='Bold' TextTrimming='CharacterEllipsis'/>
        <TextBlock x:Name='Subtitle' Foreground='#FF8FA3C4' FontSize='20' Margin='2,4,0,0' TextTrimming='CharacterEllipsis'/>
      </StackPanel>
      <TextBlock Text='SAVE MANAGER' Foreground='#FF4C6FFF' FontSize='16' FontWeight='Bold' HorizontalAlignment='Right' VerticalAlignment='Top'/>
    </Grid>

    <Grid Grid.Row='1'>
      <Grid.ColumnDefinitions>
        <ColumnDefinition Width='3*'/><ColumnDefinition x:Name='DetailColumn' Width='2*'/>
      </Grid.ColumnDefinitions>

      <ListBox x:Name='Items' Grid.Column='0' Background='Transparent' BorderThickness='0'
               ScrollViewer.HorizontalScrollBarVisibility='Disabled'
               ScrollViewer.CanContentScroll='False'>
        <ListBox.ItemContainerStyle>
          <Style TargetType='ListBoxItem'>
            <Setter Property='Template'>
              <Setter.Value>
                <ControlTemplate TargetType='ListBoxItem'>
                  <Border x:Name='B' Background='#1FFFFFFF' CornerRadius='10' Padding='20,12' Margin='0,4,12,4'
                          BorderThickness='3' BorderBrush='Transparent' Opacity='{Binding RowOpacity}'>
                    <Grid>
                      <Grid.ColumnDefinitions>
                        <ColumnDefinition Width='46'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/>
                      </Grid.ColumnDefinitions>
                      <TextBlock Text='{Binding Icon}' FontSize='26' VerticalAlignment='Center'/>
                      <TextBlock Grid.Column='1' Text='{Binding Text}' Foreground='White' FontSize='24'
                                 VerticalAlignment='Center' TextTrimming='CharacterEllipsis'/>
                      <TextBlock Grid.Column='2' Text='{Binding Value}' Foreground='#FFB7C7E8' FontSize='20'
                                 VerticalAlignment='Center' Margin='16,0,0,0'/>
                    </Grid>
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property='IsSelected' Value='True'>
                      <Setter TargetName='B' Property='Background' Value='#FF2F6FED'/>
                      <Setter TargetName='B' Property='BorderBrush' Value='White'/>
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>
        </ListBox.ItemContainerStyle>
      </ListBox>

      <Border x:Name='DetailCard' Grid.Column='1' Background='#26FFFFFF' CornerRadius='14' Padding='28' Margin='10,4,0,4'>
        <StackPanel>
          <TextBlock x:Name='DetailIcon' FontSize='54'/>
          <TextBlock x:Name='DetailTitle' Foreground='White' FontSize='28' FontWeight='SemiBold' TextWrapping='Wrap' Margin='0,10,0,12'/>
          <TextBlock x:Name='DetailText' Foreground='#FFC9D5EE' FontSize='20' TextWrapping='Wrap' LineHeight='30'/>
        </StackPanel>
      </Border>
    </Grid>

    <Border Grid.Row='2' BorderBrush='#33FFFFFF' BorderThickness='0,1,0,0' Margin='0,18,0,0' Padding='0,16,0,0'>
      <Grid>
        <StackPanel x:Name='Prompts' Orientation='Horizontal'/>
        <TextBlock x:Name='Counter' Foreground='#FF8FA3C4' FontSize='20' HorizontalAlignment='Right' VerticalAlignment='Center'/>
      </Grid>
    </Border>
  </Grid>
</Grid>";

        // XInput -----------------------------------------------------------------------------
        [StructLayout(LayoutKind.Sequential)]
        private struct XInputGamepad { public ushort wButtons; public byte bLT, bRT; public short sLX, sLY, sRX, sRY; }
        [StructLayout(LayoutKind.Sequential)]
        private struct XInputState { public uint dwPacketNumber; public XInputGamepad Gamepad; }
        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
        private static extern uint GetState14(uint index, out XInputState state);
        [DllImport("xinput1_3.dll", EntryPoint = "XInputGetState")]
        private static extern uint GetState13(uint index, out XInputState state);

        private const ushort BtnA = 0x1000, BtnB = 0x2000, BtnX = 0x4000, BtnY = 0x8000, BtnLB = 0x0100, BtnRB = 0x0200;
        private bool useLegacyXInput;
        private bool xinputUnavailable;
        private ushort lastButtons;
        private DispatcherTimer pollTimer;

        private ushort ReadButtons()
        {
            if (xinputUnavailable) return 0;
            ushort pressed = 0;
            try
            {
                for (uint i = 0; i < 4; i++)
                {
                    XInputState s;
                    var rc = useLegacyXInput ? GetState13(i, out s) : GetState14(i, out s);
                    if (rc == 0) pressed |= s.Gamepad.wButtons;
                }
            }
            catch (DllNotFoundException)
            {
                if (!useLegacyXInput) { useLegacyXInput = true; return ReadButtons(); }
                xinputUnavailable = true;
            }
            catch (EntryPointNotFoundException) { xinputUnavailable = true; }
            return pressed;
        }

        private void Poll()
        {
            var now = ReadButtons();
            var newly = (ushort)(now & ~lastButtons);
            lastButtons = now;
            if (newly == 0) return;
            if ((newly & BtnA) != 0) Accept(MenuButton.A);
            else if ((newly & BtnB) != 0) Close();
            else if ((newly & BtnX) != 0) Accept(MenuButton.X);
            else if ((newly & BtnY) != 0) Accept(MenuButton.Y);
            else if ((newly & BtnLB) != 0) Jump(-8);
            else if ((newly & BtnRB) != 0) Jump(8);
        }

        // UI ----------------------------------------------------------------------------------
        private readonly ListBox list;
        private readonly IList<MenuItemModel> items;
        private readonly MenuPrompts prompts;
        private readonly TextBlock detailIcon, detailTitle, detailText, counter;
        private Window window;
        private MenuResult result = new MenuResult();
        private bool finished;

        private FullscreenMenu(string title, string subtitle, IList<MenuItemModel> items, int selected, MenuPrompts prompts)
        {
            this.items = items;
            this.prompts = prompts;
            var root = (Grid)XamlReader.Parse(Layout);
            Content = root;
            ((TextBlock)root.FindName("Title")).Text = title;
            var sub = (TextBlock)root.FindName("Subtitle");
            sub.Text = subtitle ?? "";
            sub.Visibility = string.IsNullOrEmpty(subtitle) ? Visibility.Collapsed : Visibility.Visible;

            detailIcon = (TextBlock)root.FindName("DetailIcon");
            detailTitle = (TextBlock)root.FindName("DetailTitle");
            detailText = (TextBlock)root.FindName("DetailText");
            counter = (TextBlock)root.FindName("Counter");

            // Sem nenhum detalhe: a lista ocupa a largura toda, centralizada.
            var hasDetails = items.Any(i => !string.IsNullOrEmpty(i.Detail));
            if (!hasDetails)
            {
                ((Border)root.FindName("DetailCard")).Visibility = Visibility.Collapsed;
                ((ColumnDefinition)root.FindName("DetailColumn")).Width = new GridLength(0);
            }

            BuildPrompts((StackPanel)root.FindName("Prompts"), items.Count > 8);

            list = (ListBox)root.FindName("Items");
            list.ItemsSource = items;
            list.SelectedIndex = selected >= 0 && selected < items.Count ? selected : 0;
            list.SelectionChanged += (s, e) => UpdateDetails();
            list.PreviewKeyDown += OnKey;
            list.PreviewMouseLeftButtonUp += (s, e) =>
            {
                if (ItemsControl.ContainerFromElement(list, (DependencyObject)e.OriginalSource) != null) Accept(MenuButton.A);
            };

            Loaded += (s, e) =>
            {
                FocusSelected();
                UpdateDetails();
                lastButtons = ReadButtons(); // botões já pressionados ao abrir só valem depois de soltos
                pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
                pollTimer.Tick += (a, b) => Poll();
                pollTimer.Start();
            };
            Unloaded += (s, e) => pollTimer?.Stop();
        }

        private void BuildPrompts(StackPanel panel, bool showPaging)
        {
            AddPrompt(panel, "A", "#FF3DBE5A", prompts.A);
            AddPrompt(panel, "B", "#FFE0483E", prompts.B);
            if (!string.IsNullOrEmpty(prompts.X)) AddPrompt(panel, "X", "#FF3B82F6", prompts.X);
            if (!string.IsNullOrEmpty(prompts.Y)) AddPrompt(panel, "Y", "#FFF2B632", prompts.Y);
            if (showPaging) AddPrompt(panel, "LB RB", "#FF59627A", prompts.Page, true);
        }

        private static void AddPrompt(StackPanel panel, string key, string color, string label, bool wide = false)
        {
            var badge = new Border
            {
                Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(color),
                CornerRadius = new CornerRadius(wide ? 8 : 18),
                MinWidth = 36,
                Height = 36,
                Padding = new Thickness(wide ? 12 : 0, 0, wide ? 12 : 0, 0),
                Child = new TextBlock
                {
                    Text = key,
                    Foreground = System.Windows.Media.Brushes.White,
                    FontWeight = FontWeights.Bold,
                    FontSize = 18,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            panel.Children.Add(badge);
            panel.Children.Add(new TextBlock
            {
                Text = label,
                Foreground = System.Windows.Media.Brushes.White,
                FontSize = 20,
                Margin = new Thickness(10, 0, 34, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        private void UpdateDetails()
        {
            var item = list.SelectedItem as MenuItemModel;
            if (item != null)
            {
                detailIcon.Text = item.Icon;
                detailTitle.Text = item.Text;
                detailText.Text = item.Detail;
                counter.Text = $"{list.SelectedIndex + 1} / {items.Count}";
            }
        }

        private void FocusSelected()
        {
            list.UpdateLayout();
            list.ScrollIntoView(list.SelectedItem);
            var item = list.ItemContainerGenerator.ContainerFromIndex(list.SelectedIndex) as ListBoxItem;
            if (item != null) item.Focus(); else list.Focus();
        }

        private void Jump(int delta)
        {
            if (items.Count == 0) return;
            list.SelectedIndex = Math.Max(0, Math.Min(items.Count - 1, list.SelectedIndex + delta));
            FocusSelected();
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Enter: case Key.Space: e.Handled = true; Accept(MenuButton.A); break;
                case Key.Escape: case Key.Back: e.Handled = true; Close(); break;
                case Key.X when !string.IsNullOrEmpty(prompts.X): e.Handled = true; Accept(MenuButton.X); break;
                case Key.Y when !string.IsNullOrEmpty(prompts.Y): e.Handled = true; Accept(MenuButton.Y); break;
                case Key.PageUp: e.Handled = true; Jump(-8); break;
                case Key.PageDown: e.Handled = true; Jump(8); break;
            }
        }

        private void Accept(MenuButton button)
        {
            if (finished || list.SelectedIndex < 0) return;
            if (button == MenuButton.X && string.IsNullOrEmpty(prompts.X)) return;
            if (button == MenuButton.Y && string.IsNullOrEmpty(prompts.Y)) return;
            if (button == MenuButton.A && !items[list.SelectedIndex].IsEnabled) return;
            finished = true;
            result = new MenuResult { Index = list.SelectedIndex, Button = button };
            window.Close();
        }

        private void Close()
        {
            if (finished) return;
            finished = true;
            window.Close();
        }

        /// <summary>Mostra o menu e devolve a escolha (Index = -1 se o usuário voltar).</summary>
        public static MenuResult Show(IPlayniteAPI api, string title, string subtitle, IList<MenuItemModel> items, int selected, MenuPrompts prompts)
        {
            var view = new FullscreenMenu(title, subtitle, items, selected, prompts ?? new MenuPrompts());
            var owner = api.Dialogs.GetCurrentAppWindow();
            var window = api.Dialogs.CreateWindow(new WindowCreationOptions
            {
                ShowMinimizeButton = false,
                ShowMaximizeButton = false,
                ShowCloseButton = false
            });
            window.Title = "Save Manager";
            window.Content = view;
            window.Owner = owner;
            window.WindowStyle = WindowStyle.None;
            window.ResizeMode = ResizeMode.NoResize;
            window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            window.Width = owner?.ActualWidth ?? SystemParameters.PrimaryScreenWidth;
            window.Height = owner?.ActualHeight ?? SystemParameters.PrimaryScreenHeight;
            view.window = window;
            window.ShowDialog();
            return view.result;
        }
    }
}
