using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace ChineseView.Presentation;

/// <summary>Borderless controls that take their color from the text around them.</summary>
internal static class FlatControls
{
    /// <summary>What acts at once is a switch in Windows. A box to tick waits for a button.</summary>
    private static readonly ControlTemplate SwitchTemplate = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="CheckBox">
          <Grid x:Name="Row" Background="Transparent">
            <Grid.ColumnDefinitions>
              <ColumnDefinition />
              <ColumnDefinition Width="Auto" />
            </Grid.ColumnDefinitions>
            <ContentPresenter VerticalAlignment="Center" />
            <Grid Grid.Column="1" Width="40" Height="20" Margin="24,0,0,0" VerticalAlignment="Center">
              <Border x:Name="Track" CornerRadius="10" BorderThickness="1"
                      BorderBrush="{TemplateBinding Foreground}" Background="Transparent" />
              <Ellipse x:Name="Knob" Width="12" Height="12" Margin="4,0,4,0" HorizontalAlignment="Left"
                       Fill="{TemplateBinding Foreground}" />
            </Grid>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property="IsChecked" Value="True">
              <Setter TargetName="Track" Property="Background"
                      Value="{Binding BorderBrush, RelativeSource={RelativeSource TemplatedParent}}" />
              <Setter TargetName="Track" Property="BorderBrush"
                      Value="{Binding BorderBrush, RelativeSource={RelativeSource TemplatedParent}}" />
              <Setter TargetName="Knob" Property="HorizontalAlignment" Value="Right" />
              <Setter TargetName="Knob" Property="Fill"
                      Value="{Binding Background, RelativeSource={RelativeSource TemplatedParent}}" />
            </Trigger>
            <Trigger Property="IsMouseOver" Value="True">
              <Setter TargetName="Knob" Property="Width" Value="14" />
              <Setter TargetName="Knob" Property="Height" Value="14" />
              <Setter TargetName="Knob" Property="Margin" Value="3,0,3,0" />
            </Trigger>
            <Trigger Property="IsEnabled" Value="False">
              <Setter TargetName="Row" Property="Opacity" Value="0.4" />
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    private static readonly ResourceDictionary Styles = (ResourceDictionary)XamlReader.Parse("""
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Style x:Key="Button" TargetType="Button">
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="Button">
                  <Grid Background="Transparent">
                    <Border x:Name="Hover" CornerRadius="6" Opacity="0"
                            Background="{TemplateBinding Foreground}" />
                    <ContentPresenter Margin="{TemplateBinding Padding}"
                                      HorizontalAlignment="Center" VerticalAlignment="Center" />
                  </Grid>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsMouseOver" Value="True">
                      <Setter TargetName="Hover" Property="Opacity" Value="0.14" />
                    </Trigger>
                    <Trigger Property="IsPressed" Value="True">
                      <Setter TargetName="Hover" Property="Opacity" Value="0.24" />
                    </Trigger>
                    <Trigger Property="IsEnabled" Value="False">
                      <Setter Property="Opacity" Value="0.35" />
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>
          <!-- Only the icon has the font of the icons. The menus and hints of a button take its font, and theirs is text. -->
          <Style x:Key="IconButton" TargetType="Button" BasedOn="{StaticResource Button}">
            <Setter Property="ContentTemplate">
              <Setter.Value>
                <DataTemplate>
                  <TextBlock Text="{Binding}" FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" />
                </DataTemplate>
              </Setter.Value>
            </Setter>
          </Style>
          <!-- For the contrast themes. A fill would need other colors for all the texts of the row. -->
          <Style x:Key="OutlinedRow" TargetType="ListBoxItem">
            <Setter Property="Padding" Value="10" />
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="ListBoxItem">
                  <Border x:Name="Outline" Background="Transparent" BorderBrush="Transparent" BorderThickness="2" CornerRadius="6"
                          Padding="{TemplateBinding Padding}">
                    <ContentPresenter />
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsMouseOver" Value="True">
                      <Setter TargetName="Outline" Property="BorderBrush" Value="{DynamicResource Muted}" />
                    </Trigger>
                    <Trigger Property="IsSelected" Value="True">
                      <Setter TargetName="Outline" Property="BorderBrush" Value="{DynamicResource Accent}" />
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>
          <Style x:Key="ScrollBar" TargetType="ScrollBar">
            <Setter Property="Width" Value="6" />
            <Setter Property="MinWidth" Value="6" />
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="ScrollBar">
                  <Track x:Name="PART_Track" IsDirectionReversed="True">
                    <Track.Thumb>
                      <Thumb>
                        <Thumb.Template>
                          <ControlTemplate TargetType="Thumb">
                            <Border CornerRadius="3" Background="{DynamicResource ScrollThumb}" />
                          </ControlTemplate>
                        </Thumb.Template>
                      </Thumb>
                    </Track.Thumb>
                  </Track>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>
        </ResourceDictionary>
        """);

    /// <summary>A row of a list with "Accent" and "Muted" in its resources.</summary>
    public static Style OutlinedRowStyle => (Style)Styles["OutlinedRow"];

    /// <summary>The color of the scroll bar, in the resources of what scrolls.</summary>
    public const string ScrollThumbKey = "ScrollThumb";

    public static Brush CreateScrollThumbBrush(Color text) =>
        new SolidColorBrush(ContrastTheme.IsOn ? text : Color.FromArgb(128, 128, 136, 144));

    public static Style ButtonStyle => (Style)Styles["Button"];

    public static Style IconButtonStyle => (Style)Styles["IconButton"];

    public static Style ScrollBarStyle => (Style)Styles["ScrollBar"];

    public static Button CreateButton(string text, string? toolTip = null) => new()
    {
        Content = text,
        ToolTip = toolTip,
        Style = ButtonStyle,
        Padding = new Thickness(8, 5, 8, 5),
        Cursor = Cursors.Hand,
        Focusable = false
    };

    /// <summary>An icon says nothing to a screen reader: give it a name with <see cref="Describe"/>.</summary>
    public static Button CreateIconButton(string icon)
    {
        var button = CreateButton(icon);
        button.Style = IconButtonStyle;
        return button;
    }

    /// <summary>An option that acts at once.</summary>
    public static CheckBox CreateSwitch(string title, string? note, bool value, Brush text, Brush muted, Brush accent, Brush page)
    {
        var texts = new StackPanel();
        texts.Children.Add(new TextBlock { Text = title, Foreground = text, TextWrapping = TextWrapping.Wrap });
        if (note is not null) texts.Children.Add(new TextBlock { Text = note, FontSize = 12, Foreground = muted, TextWrapping = TextWrapping.Wrap });
        var checkBox = new CheckBox
        {
            Content = texts,
            IsChecked = value,
            Margin = new Thickness(0, 5, 0, 5),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Foreground = muted,
            BorderBrush = accent,
            Background = page,
            Cursor = Cursors.Hand,
            Template = SwitchTemplate
        };
        AutomationProperties.SetName(checkBox, title);
        checkBox.Checked += (_, _) => Slide(-20);
        checkBox.Unchecked += (_, _) => Slide(20);
        return checkBox;

        void Slide(double distance)
        {
            // It may be set before it is shown.
            if (!checkBox.IsVisible || Motion.FindPart<UIElement>(checkBox, "Knob") is not { } knob) return;
            Motion.SlideFrom(knob, distance);
            if (Motion.FindPart<UIElement>(checkBox, "Track") is { } track) Motion.Fade(track, 0.3, 1);
        }
    }

    public static void Describe(Button button, string name, string toolTip)
    {
        button.ToolTip = toolTip;
        AutomationProperties.SetName(button, name);
    }
}
