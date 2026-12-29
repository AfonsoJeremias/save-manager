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
            if (finished || frame == null) return;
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
        // A janela e o controle são criados uma única vez e reaproveitados: ao navegar entre menus
        // só o conteúdo muda (a janela apenas fica oculta enquanto uma ação roda), o que elimina
        // o "pisca" de fechar e recriar a janela a cada menu.
        private static FullscreenMenu instance;
        private static Window hostWindow;

        private ListBox list;
        private TextBlock titleText, subtitleText, detailIcon, detailTitle, detailText, counter;
        private Border detailCard;
        private ColumnDefinition detailColumn;
        private StackPanel promptPanel;
        private IList<MenuItemModel> items = new List<MenuItemModel>();
        private MenuPrompts prompts = new MenuPrompts();
        private Window window;
        private MenuResult result = new MenuResult();
        private bool finished;
        private DispatcherFrame frame;

        private FullscreenMenu()
        {
            var root = (Grid)XamlReader.Parse(Layout);
            Content = root;
            titleText = (TextBlock)root.FindName("Title");
            subtitleText = (TextBlock)root.FindName("Subtitle");
            detailIcon = (TextBlock)root.FindName("DetailIcon");
            detailTitle = (TextBlock)root.FindName("DetailTitle");
            detailText = (TextBlock)root.FindName("DetailText");
            counter = (TextBlock)root.FindName("Counter");
            detailCard = (Border)root.FindName("DetailCard");
            detailColumn = (ColumnDefinition)root.FindName("DetailColumn");
            promptPanel = (StackPanel)root.FindName("Prompts");

            list = (ListBox)root.FindName("Items");
            list.SelectionChanged += (s, e) => UpdateDetails();
            list.PreviewKeyDown += OnKey;
            list.PreviewMouseLeftButtonUp += (s, e) =>
            {
                if (ItemsControl.ContainerFromElement(list, (DependencyObject)e.OriginalSource) != null) Accept(MenuButton.A);
            };
        }

        private void Configure(string title, string subtitle, IList<MenuItemModel> newItems, int selected, MenuPrompts newPrompts)
        {
            items = newItems;
            prompts = newPrompts;
            finished = false;
            result = new MenuResult();
            lastButtons = ReadButtons(); // botão ainda pressionado do menu anterior só vale depois de solto

            titleText.Text = title ?? "";
            subtitleText.Text = subtitle ?? "";
            subtitleText.Visibility = string.IsNullOrEmpty(subtitle) ? Visibility.Collapsed : Visibility.Visible;

            // Sem nenhum detalhe: a lista ocupa a largura toda.
            var hasDetails = items.Any(i => !string.IsNullOrEmpty(i.Detail));
            detailCard.Visibility = hasDetails ? Visibility.Visible : Visibility.Collapsed;
            detailColumn.Width = hasDetails ? new GridLength(2, GridUnitType.Star) : new GridLength(0);

            promptPanel.Children.Clear();
            BuildPrompts(promptPanel, items.Count > 8);

            list.ItemsSource = items;
            list.SelectedIndex = selected >= 0 && selected < items.Count ? selected : 0;
            UpdateDetails();
        }

        private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if ((bool)e.NewValue)
            {
                if (pollTimer == null)
                {
                    pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
                    pollTimer.Tick += (a, b) => Poll();
                }
                pollTimer.Start();
            }
            else
            {
                pollTimer?.Stop();
            }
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
            if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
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
            EndModal();
        }

        /// <summary>
        /// Termina só a espera pela escolha. A janela continua visível: o próximo menu troca o conteúdo
        /// no lugar e os diálogos do Playnite abrem por cima dela (como no QuickAdd), sem piscar.
        /// </summary>
        private void EndModal()
        {
            if (frame != null) frame.Continue = false;
        }

        private void Close()
        {
            if (finished) return;
            finished = true;
            EndModal();
        }

        private static void CreateHost(IPlayniteAPI api)
        {
            var owner = api.Dialogs.GetCurrentAppWindow();
            var window = api.Dialogs.CreateWindow(new WindowCreationOptions
            {
                ShowMinimizeButton = false,
                ShowMaximizeButton = false,
                ShowCloseButton = false
            });
            var view = new FullscreenMenu();
            window.Title = "Save Manager";
            window.Content = view;
            window.Owner = owner;
            window.WindowStyle = WindowStyle.None;
            window.ResizeMode = ResizeMode.NoResize;
            window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            ApplyOwnerBounds(window, owner);
            view.window = window;
            window.IsVisibleChanged += view.OnVisibleChanged;
            window.Closed += (s, e) =>
            {
                // Se o Playnite fechar a janela, a próxima chamada cria outra.
                if (ReferenceEquals(hostWindow, window)) { hostWindow = null; instance = null; }
                view.pollTimer?.Stop();
                view.finished = true;
                if (view.frame != null) view.frame.Continue = false; // nunca deixa a chamada presa
            };
            hostWindow = window;
            instance = view;
        }

        private static void ApplyOwnerBounds(Window window, Window owner)
        {
            try
            {
                var source = owner != null ? PresentationSource.FromVisual(owner) : null;
                if (source == null || owner.ActualWidth < 1) { window.WindowState = WindowState.Maximized; return; }
                var topLeft = source.CompositionTarget.TransformFromDevice.Transform(owner.PointToScreen(new Point(0, 0)));
                window.WindowState = WindowState.Normal;
                window.Left = topLeft.X;
                window.Top = topLeft.Y;
                window.Width = owner.ActualWidth;
                window.Height = owner.ActualHeight;
            }
            catch { window.WindowState = WindowState.Maximized; }
        }

        private static int hideToken;

        /// <summary>Mostra o menu e devolve a escolha (Index = -1 se o usuário voltar).</summary>
        public static MenuResult Show(IPlayniteAPI api, string title, string subtitle, IList<MenuItemModel> items, int selected, MenuPrompts prompts)
        {
            if (instance == null || hostWindow == null) CreateHost(api);
            var view = instance;
            var window = hostWindow;

            hideToken++; // cancela o "esconder" agendado: continuamos na mesma sessão de menus
            view.Configure(title, subtitle, items, selected, prompts ?? new MenuPrompts());

            if (!window.IsVisible) window.Show();
            window.Activate();
            view.Dispatcher.BeginInvoke(new Action(view.FocusSelected), DispatcherPriority.Loaded);

            // Espera a escolha com um laço de mensagens próprio; a janela não é fechada nem escondida.
            view.frame = new DispatcherFrame();
            Dispatcher.PushFrame(view.frame);
            var chosen = view.result;
            view.frame = null;

            // Só esconde quando o fluxo de menus terminou: se outro menu abrir logo em seguida
            // (navegação) o Show acima cancela isso. Se um diálogo do Playnite abrir antes, ele fica por cima.
            var token = ++hideToken;
            window.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (token == hideToken && window.IsVisible) window.Hide();
            }), DispatcherPriority.Background);

            return chosen;
        }
    }
}
