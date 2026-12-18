using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace SlateGate.Ssms.UI
{
    /// <summary>Light and dark palettes plus control templates for SlateGate windows. Follows the Windows app theme.</summary>
    internal static class SgTheme
    {
        public const string IconFont = "Segoe Fluent Icons, Segoe MDL2 Assets";

        public static bool SystemIsDark()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k != null ? k.GetValue("AppsUseLightTheme") : null;
                    return v is int && (int)v == 0;
                }
            }
            catch { return false; }
        }

        /// <summary>Puts the palette brushes into the resource dictionary. Controls use them through DynamicResource, so this can be called again to switch.</summary>
        public static void ApplyPalette(ResourceDictionary res, bool dark)
        {
            Set(res, "SgBg", dark ? "#1F1F1F" : "#FFFFFF");
            Set(res, "SgSurface", dark ? "#252526" : "#F6F7F9");
            Set(res, "SgPanel", dark ? "#2B2B2E" : "#FFFFFF");
            Set(res, "SgBorder", dark ? "#3C3C41" : "#DFE2E7");
            Set(res, "SgBorderStrong", dark ? "#56565C" : "#C3C8D0");
            Set(res, "SgText", dark ? "#E8E8E8" : "#1F2328");
            Set(res, "SgSubText", dark ? "#A0A4AB" : "#6A717C");
            Set(res, "SgAccent", "#E8381F");
            Set(res, "SgAccentHover", dark ? "#FF5238" : "#D22F18");
            Set(res, "SgAccentText", "#FFFFFF");
            Set(res, "SgAccentSoft", dark ? "#3A2420" : "#FDECE9");
            Set(res, "SgHover", dark ? "#323236" : "#EEF0F3");
            Set(res, "SgPressed", dark ? "#3A3A3F" : "#E3E6EA");
            Set(res, "SgSelBg", dark ? "#264F78" : "#D6E8FF");
            Set(res, "SgSelText", dark ? "#FFFFFF" : "#0B1F33");
            Set(res, "SgHeaderBg", dark ? "#252526" : "#F6F7F9");
            Set(res, "SgGridLine", dark ? "#2F2F33" : "#ECEEF1");
            Set(res, "SgAltRow", dark ? "#232325" : "#FAFBFC");
            Set(res, "SgNull", dark ? "#6E737B" : "#A0A6AE");
            Set(res, "SgInputBg", dark ? "#1B1B1C" : "#FFFFFF");
            Set(res, "SgThumb", dark ? "#4E5157" : "#C5CAD1");
            Set(res, "SgThumbHover", dark ? "#6A6E75" : "#A9AFB8");
            Set(res, "SgShadow", dark ? "#99000000" : "#33000000");
            // The ScrollViewer corner between the two scroll bars uses this system key.
            res[SystemColors.ControlBrushKey] = Brush(dark ? "#1F1F1F" : "#FFFFFF");
        }

        private static void Set(ResourceDictionary res, string key, string color) { res[key] = Brush(color); }

        private static SolidColorBrush Brush(string color)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            b.Freeze();
            return b;
        }

        public static ResourceDictionary Styles()
        {
            return (ResourceDictionary)XamlReader.Parse(Xaml);
        }

        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        /// <summary>Dark or light title bar (Windows 10 2004+ / Windows 11).</summary>
        public static void TitleBar(Window w, bool dark)
        {
            try
            {
                var h = new WindowInteropHelper(w).Handle;
                if (h == IntPtr.Zero) return;
                int v = dark ? 1 : 0;
                if (DwmSetWindowAttribute(h, 20, ref v, 4) != 0) DwmSetWindowAttribute(h, 19, ref v, 4);
            }
            catch { }
        }

        private const string Xaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                    xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>

  <!-- Buttons -->
  <Style TargetType='Button'>
    <Setter Property='Foreground' Value='{DynamicResource SgText}'/>
    <Setter Property='Background' Value='{DynamicResource SgPanel}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource SgBorder}'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Padding' Value='12,5'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='B' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                  BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='6' Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='B' Property='Background' Value='{DynamicResource SgHover}'/></Trigger>
            <Trigger Property='IsPressed' Value='True'><Setter TargetName='B' Property='Background' Value='{DynamicResource SgPressed}'/></Trigger>
            <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='B' Property='BorderBrush' Value='{DynamicResource SgAccent}'/></Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='SgPrimary' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
    <Setter Property='Foreground' Value='{DynamicResource SgAccentText}'/>
    <Setter Property='Background' Value='{DynamicResource SgAccent}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource SgAccent}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='B' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                  BorderThickness='1' CornerRadius='6' Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='B' Property='Background' Value='{DynamicResource SgAccentHover}'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='SgIconButton' TargetType='Button'>
    <Setter Property='Foreground' Value='{DynamicResource SgSubText}'/>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='Padding' Value='4'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='FontFamily' Value='Segoe Fluent Icons, Segoe MDL2 Assets'/>
    <Setter Property='FontSize' Value='11'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='B' Background='{TemplateBinding Background}' CornerRadius='4' Padding='{TemplateBinding Padding}'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='B' Property='Background' Value='{DynamicResource SgPressed}'/>
              <Setter Property='Foreground' Value='{DynamicResource SgText}'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- Text box -->
  <Style TargetType='TextBox'>
    <Setter Property='Foreground' Value='{DynamicResource SgText}'/>
    <Setter Property='Background' Value='{DynamicResource SgInputBg}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource SgBorder}'/>
    <Setter Property='CaretBrush' Value='{DynamicResource SgText}'/>
    <Setter Property='SelectionBrush' Value='{DynamicResource SgAccent}'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Padding' Value='8,5'/>
    <Setter Property='VerticalContentAlignment' Value='Center'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TextBox'>
          <Border x:Name='B' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                  BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='6' SnapsToDevicePixels='True'>
            <ScrollViewer x:Name='PART_ContentHost' Margin='{TemplateBinding Padding}' VerticalAlignment='Center' Focusable='False'
                          HorizontalScrollBarVisibility='Hidden' VerticalScrollBarVisibility='Hidden'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='B' Property='BorderBrush' Value='{DynamicResource SgBorderStrong}'/></Trigger>
            <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='B' Property='BorderBrush' Value='{DynamicResource SgAccent}'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- Check box -->
  <Style TargetType='CheckBox'>
    <Setter Property='Foreground' Value='{DynamicResource SgText}'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='CheckBox'>
          <Grid Background='Transparent'>
            <Grid.ColumnDefinitions><ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions>
            <Border x:Name='Box' Width='16' Height='16' CornerRadius='4' BorderThickness='1' VerticalAlignment='Center'
                    BorderBrush='{DynamicResource SgBorderStrong}' Background='{DynamicResource SgInputBg}'>
              <Grid>
                <Path x:Name='Tick' Data='M 3,8 L 6.5,11.5 L 13,4.5' Stroke='{DynamicResource SgAccentText}' StrokeThickness='1.8'
                      StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round' Visibility='Collapsed'/>
                <Rectangle x:Name='Dash' Width='8' Height='2' RadiusX='1' RadiusY='1' Fill='{DynamicResource SgAccentText}' Visibility='Collapsed'/>
              </Grid>
            </Border>
            <ContentPresenter Grid.Column='1' Margin='8,0,0,0' VerticalAlignment='Center' RecognizesAccessKey='False'/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Box' Property='BorderBrush' Value='{DynamicResource SgAccent}'/></Trigger>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='Box' Property='Background' Value='{DynamicResource SgAccent}'/>
              <Setter TargetName='Box' Property='BorderBrush' Value='{DynamicResource SgAccent}'/>
              <Setter TargetName='Tick' Property='Visibility' Value='Visible'/>
            </Trigger>
            <Trigger Property='IsChecked' Value='{x:Null}'>
              <Setter TargetName='Box' Property='Background' Value='{DynamicResource SgAccent}'/>
              <Setter TargetName='Box' Property='BorderBrush' Value='{DynamicResource SgAccent}'/>
              <Setter TargetName='Dash' Property='Visibility' Value='Visible'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- Combo box -->
  <Style TargetType='ComboBoxItem'>
    <Setter Property='Foreground' Value='{DynamicResource SgText}'/>
    <Setter Property='Padding' Value='10,5'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBoxItem'>
          <Border x:Name='B' Background='Transparent' CornerRadius='4' Padding='{TemplateBinding Padding}' Margin='3,1'>
            <ContentPresenter/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='B' Property='Background' Value='{DynamicResource SgHover}'/></Trigger>
            <Trigger Property='IsSelected' Value='True'><Setter TargetName='B' Property='Background' Value='{DynamicResource SgAccentSoft}'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='ComboBox'>
    <Setter Property='Foreground' Value='{DynamicResource SgText}'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='MaxDropDownHeight' Value='320'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBox'>
          <Grid>
            <ToggleButton Focusable='False' ClickMode='Press' Cursor='Hand'
                          IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'>
              <ToggleButton.Template>
                <ControlTemplate TargetType='ToggleButton'>
                  <Border x:Name='B' Background='{DynamicResource SgInputBg}' BorderBrush='{DynamicResource SgBorder}' BorderThickness='1' CornerRadius='6'>
                    <TextBlock Text='&#xE70D;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='10' Foreground='{DynamicResource SgSubText}'
                               HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,10,0'/>
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='B' Property='BorderBrush' Value='{DynamicResource SgBorderStrong}'/></Trigger>
                    <Trigger Property='IsChecked' Value='True'><Setter TargetName='B' Property='BorderBrush' Value='{DynamicResource SgAccent}'/></Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </ToggleButton.Template>
            </ToggleButton>
            <ContentPresenter IsHitTestVisible='False' Margin='10,5,30,5' VerticalAlignment='Center' HorizontalAlignment='Left'
                              Content='{TemplateBinding SelectionBoxItem}' ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}'/>
            <Popup IsOpen='{TemplateBinding IsDropDownOpen}' Placement='Bottom' AllowsTransparency='True' Focusable='False' PopupAnimation='Fade'>
              <Border Background='{DynamicResource SgPanel}' BorderBrush='{DynamicResource SgBorder}' BorderThickness='1' CornerRadius='6'
                      Margin='0,4,0,0' Padding='0,3' MinWidth='{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}'
                      MaxHeight='{TemplateBinding MaxDropDownHeight}'>
                <ScrollViewer VerticalScrollBarVisibility='Auto'><ItemsPresenter KeyboardNavigation.DirectionalNavigation='Contained'/></ScrollViewer>
              </Border>
            </Popup>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- Scroll bars: thin, rounded -->
  <Style x:Key='SgScrollPage' TargetType='RepeatButton'>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='IsTabStop' Value='False'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style x:Key='SgScrollThumb' TargetType='Thumb'>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Thumb'>
          <Border x:Name='T' Background='{DynamicResource SgThumb}' CornerRadius='4'/>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='T' Property='Background' Value='{DynamicResource SgThumbHover}'/></Trigger>
            <Trigger Property='IsDragging' Value='True'><Setter TargetName='T' Property='Background' Value='{DynamicResource SgThumbHover}'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='ScrollBar'>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='Width' Value='12'/>
    <Setter Property='MinWidth' Value='12'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ScrollBar'>
          <Grid Background='{TemplateBinding Background}'>
            <Track x:Name='PART_Track' IsDirectionReversed='True' Focusable='False'>
              <Track.DecreaseRepeatButton><RepeatButton Command='ScrollBar.PageUpCommand' Style='{StaticResource SgScrollPage}'/></Track.DecreaseRepeatButton>
              <Track.Thumb><Thumb Style='{StaticResource SgScrollThumb}' Margin='3,2'/></Track.Thumb>
              <Track.IncreaseRepeatButton><RepeatButton Command='ScrollBar.PageDownCommand' Style='{StaticResource SgScrollPage}'/></Track.IncreaseRepeatButton>
            </Track>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
    <Style.Triggers>
      <Trigger Property='Orientation' Value='Horizontal'>
        <Setter Property='Width' Value='Auto'/>
        <Setter Property='MinWidth' Value='0'/>
        <Setter Property='Height' Value='12'/>
        <Setter Property='MinHeight' Value='12'/>
        <Setter Property='Template'>
          <Setter.Value>
            <ControlTemplate TargetType='ScrollBar'>
              <Grid Background='{TemplateBinding Background}'>
                <Track x:Name='PART_Track' IsDirectionReversed='False' Focusable='False'>
                  <Track.DecreaseRepeatButton><RepeatButton Command='ScrollBar.PageLeftCommand' Style='{StaticResource SgScrollPage}'/></Track.DecreaseRepeatButton>
                  <Track.Thumb><Thumb Style='{StaticResource SgScrollThumb}' Margin='2,3'/></Track.Thumb>
                  <Track.IncreaseRepeatButton><RepeatButton Command='ScrollBar.PageRightCommand' Style='{StaticResource SgScrollPage}'/></Track.IncreaseRepeatButton>
                </Track>
              </Grid>
            </ControlTemplate>
          </Setter.Value>
        </Setter>
      </Trigger>
    </Style.Triggers>
  </Style>

  <!-- Data grid -->
  <Style TargetType='DataGrid'>
    <Setter Property='Background' Value='{DynamicResource SgBg}'/>
    <Setter Property='Foreground' Value='{DynamicResource SgText}'/>
    <Setter Property='BorderThickness' Value='0'/>
    <Setter Property='RowBackground' Value='{DynamicResource SgBg}'/>
    <Setter Property='AlternatingRowBackground' Value='{DynamicResource SgAltRow}'/>
    <Setter Property='HorizontalGridLinesBrush' Value='{DynamicResource SgGridLine}'/>
    <Setter Property='VerticalGridLinesBrush' Value='{DynamicResource SgGridLine}'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
  </Style>

  <Style x:Key='SgGripper' TargetType='Thumb'>
    <Setter Property='Width' Value='8'/>
    <Setter Property='Cursor' Value='SizeWE'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Thumb'><Border Background='Transparent'/></ControlTemplate></Setter.Value></Setter>
  </Style>

  <Style TargetType='DataGridColumnHeader'>
    <Setter Property='Foreground' Value='{DynamicResource SgText}'/>
    <Setter Property='Background' Value='{DynamicResource SgHeaderBg}'/>
    <Setter Property='Padding' Value='10,6,4,6'/>
    <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='DataGridColumnHeader'>
          <Grid>
            <Border x:Name='B' Background='{TemplateBinding Background}' BorderBrush='{DynamicResource SgBorder}' BorderThickness='0,0,1,1' Padding='{TemplateBinding Padding}'>
              <ContentPresenter HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='Center'/>
            </Border>
            <Thumb x:Name='PART_LeftHeaderGripper' HorizontalAlignment='Left' Style='{StaticResource SgGripper}'/>
            <Thumb x:Name='PART_RightHeaderGripper' HorizontalAlignment='Right' Style='{StaticResource SgGripper}'/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='B' Property='Background' Value='{DynamicResource SgHover}'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='DataGridRowHeader'>
    <Setter Property='Foreground' Value='{DynamicResource SgSubText}'/>
    <Setter Property='FontSize' Value='11'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='DataGridRowHeader'>
          <Border x:Name='B' Background='{DynamicResource SgHeaderBg}' BorderBrush='{DynamicResource SgBorder}' BorderThickness='0,0,1,0' Padding='4,0,8,0'>
            <ContentPresenter HorizontalAlignment='Right' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsRowSelected' Value='True'>
              <Setter TargetName='B' Property='Background' Value='{DynamicResource SgSelBg}'/>
              <Setter Property='Foreground' Value='{DynamicResource SgSelText}'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='DataGridRow'>
    <Style.Triggers>
      <Trigger Property='IsMouseOver' Value='True'><Setter Property='Background' Value='{DynamicResource SgHover}'/></Trigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='DataGridCell'>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='BorderBrush' Value='Transparent'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='DataGridCell'>
          <Border x:Name='B' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' SnapsToDevicePixels='True'>
            <ContentPresenter VerticalAlignment='Center'/>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
    <Style.Triggers>
      <Trigger Property='IsSelected' Value='True'>
        <Setter Property='Background' Value='{DynamicResource SgSelBg}'/>
        <Setter Property='Foreground' Value='{DynamicResource SgSelText}'/>
      </Trigger>
      <Trigger Property='IsKeyboardFocusWithin' Value='True'>
        <Setter Property='BorderBrush' Value='{DynamicResource SgAccent}'/>
      </Trigger>
    </Style.Triggers>
  </Style>

  <!-- Select-all corner of the data grid -->
  <Style x:Key='{ComponentResourceKey ResourceId=DataGridSelectAllButtonStyle, TypeInTargetAssembly={x:Type DataGrid}}' TargetType='Button'>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border Background='{DynamicResource SgHeaderBg}' BorderBrush='{DynamicResource SgBorder}' BorderThickness='0,0,1,1'/>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- Context menu -->
  <Style TargetType='ContextMenu'>
    <Setter Property='Foreground' Value='{DynamicResource SgText}'/>
    <Setter Property='HasDropShadow' Value='False'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ContextMenu'>
          <Border Background='{DynamicResource SgPanel}' BorderBrush='{DynamicResource SgBorder}' BorderThickness='1' CornerRadius='8' Padding='4' Margin='0,0,8,8'>
            <Border.Effect><DropShadowEffect BlurRadius='14' ShadowDepth='3' Opacity='0.25'/></Border.Effect>
            <StackPanel IsItemsHost='True' KeyboardNavigation.DirectionalNavigation='Cycle'/>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='MenuItem'>
    <Setter Property='Foreground' Value='{DynamicResource SgText}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='MenuItem'>
          <Border x:Name='B' Background='Transparent' CornerRadius='4' Padding='10,6' MinWidth='220'>
            <Grid>
              <Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
              <ContentPresenter ContentSource='Header' RecognizesAccessKey='True' VerticalAlignment='Center'/>
              <TextBlock Grid.Column='1' Text='{TemplateBinding InputGestureText}' Margin='24,0,0,0' Foreground='{DynamicResource SgSubText}' VerticalAlignment='Center'/>
            </Grid>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='B' Property='Background' Value='{DynamicResource SgHover}'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='Separator'>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Separator'><Border Height='1' Margin='6,4' Background='{DynamicResource SgBorder}'/></ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- Tool tip -->
  <Style TargetType='ToolTip'>
    <Setter Property='Foreground' Value='{DynamicResource SgText}'/>
    <Setter Property='HasDropShadow' Value='False'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ToolTip'>
          <Border Background='{DynamicResource SgPanel}' BorderBrush='{DynamicResource SgBorder}' BorderThickness='1' CornerRadius='6' Padding='8,5'>
            <ContentPresenter/>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>";
    }
}
