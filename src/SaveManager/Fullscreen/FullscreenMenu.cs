using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using Playnite.SDK;

namespace SaveManager.Fullscreen
{
    /// <summary>
    /// UserControl próprio do modo Fullscreen: título + lista grande navegável por controle.
    /// Cima/baixo navega, Enter confirma, Esc/Backspace volta.
    /// </summary>
    public class FullscreenMenu : UserControl
    {
        private const string Layout = @"
<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
      xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' Background='#F2101418'>
  <Grid Margin='80,50' MaxWidth='1100'>
    <Grid.RowDefinitions><RowDefinition Height='Auto'/><RowDefinition Height='*'/></Grid.RowDefinitions>
    <TextBlock x:Name='Title' Foreground='White' FontSize='38' FontWeight='Bold' TextWrapping='Wrap' Margin='0,0,0,24'/>
    <ListBox x:Name='Items' Grid.Row='1' Background='Transparent' BorderThickness='0'
             ScrollViewer.HorizontalScrollBarVisibility='Disabled' KeyboardNavigation.DirectionalNavigation='Cycle'>
      <ListBox.ItemContainerStyle>
        <Style TargetType='ListBoxItem'>
          <Setter Property='Template'>
            <Setter.Value>
              <ControlTemplate TargetType='ListBoxItem'>
                <Border x:Name='B' Background='#22FFFFFF' CornerRadius='8' Padding='24,14' Margin='0,4' BorderThickness='3' BorderBrush='Transparent'>
                  <TextBlock Text='{Binding}' Foreground='White' FontSize='26' TextWrapping='Wrap'/>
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
  </Grid>
</Grid>";

        private readonly ListBox list;
        private Window window;
        private int result = -1;

        private FullscreenMenu(string title, IList<string> items, int selected)
        {
            var root = (Grid)XamlReader.Parse(Layout);
            Content = root;
            ((TextBlock)root.FindName("Title")).Text = title;
            list = (ListBox)root.FindName("Items");
            list.ItemsSource = items;
            list.SelectedIndex = selected >= 0 && selected < items.Count ? selected : 0;
            list.PreviewKeyDown += OnKey;
            list.PreviewMouseLeftButtonUp += (s, e) =>
            {
                if (ItemsControl.ContainerFromElement(list, (DependencyObject)e.OriginalSource) != null) Accept();
            };
            Loaded += (s, e) => FocusSelected();
        }

        private void FocusSelected()
        {
            list.UpdateLayout();
            list.ScrollIntoView(list.SelectedItem);
            var item = list.ItemContainerGenerator.ContainerFromIndex(list.SelectedIndex) as ListBoxItem;
            if (item != null) item.Focus(); else list.Focus();
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter || e.Key == Key.Space)
            {
                e.Handled = true;
                Accept();
            }
            else if (e.Key == Key.Escape || e.Key == Key.Back)
            {
                e.Handled = true;
                window.Close();
            }
        }

        private void Accept()
        {
            result = list.SelectedIndex;
            window.Close();
        }

        /// <summary>Retorna o índice escolhido ou -1 se o usuário voltar.</summary>
        public static int Show(IPlayniteAPI api, string title, IList<string> items, int selected = 0)
        {
            var view = new FullscreenMenu(title, items, selected);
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
