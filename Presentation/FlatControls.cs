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
                            <Border CornerRadius="3" Background="#80808890" />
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

    public static void Describe(Button button, string name, string toolTip)
    {
        button.ToolTip = toolTip;
        AutomationProperties.SetName(button, name);
    }
}
