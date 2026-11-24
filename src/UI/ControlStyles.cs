namespace MarginDesktop.UI {
  // Base Quiet Paper ResourceDictionary XAML templates (C# 5 / .NET 4.8 WPF compatible).
  internal static class ControlStyles {
    internal static string ButtonTemplate(int radius) {
      return @"<ControlTemplate TargetType='Button'>
        <Grid SnapsToDevicePixels='True'>
          <Border x:Name='chrome' CornerRadius='" + radius + @"' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}'/>
          <Border x:Name='wash' CornerRadius='" + radius + @"' Background='Transparent'/>
          <ContentPresenter Margin='{TemplateBinding Padding}' HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='{TemplateBinding VerticalContentAlignment}' RecognizesAccessKey='True'/>
        </Grid>
        <ControlTemplate.Triggers>
          <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='wash' Property='Background' Value='{DynamicResource PHover}'/></Trigger>
          <Trigger Property='IsPressed' Value='True'><Setter TargetName='wash' Property='Background' Value='{DynamicResource PPressed}'/></Trigger>
          <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.42'/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>";
    }

    internal static string BuildMarkup() {
      return @"<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Style x:Key='PFocus'>
    <Setter Property='Control.Template'><Setter.Value><ControlTemplate>
      <Border Margin='-3' CornerRadius='9' BorderThickness='2' BorderBrush='{DynamicResource PAccent}' SnapsToDevicePixels='True'/>
    </ControlTemplate></Setter.Value></Setter>
  </Style>

  <Style TargetType='Button'>
    <Setter Property='Foreground' Value='{DynamicResource PInk}'/>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='BorderBrush' Value='Transparent'/>
    <Setter Property='BorderThickness' Value='0'/>
    <Setter Property='Padding' Value='10,0'/>
    <Setter Property='MinHeight' Value='28'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='HorizontalContentAlignment' Value='Center'/>
    <Setter Property='VerticalContentAlignment' Value='Center'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource PFocus}'/>
    <Setter Property='Template'><Setter.Value>" + ButtonTemplate(8) + @"</Setter.Value></Setter>
  </Style>

  <Style x:Key='PIconButton' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
    <Setter Property='Width' Value='28'/>
    <Setter Property='Height' Value='28'/>
    <Setter Property='Padding' Value='0'/>
    <Setter Property='Foreground' Value='{DynamicResource PInk2}'/>
  </Style>

  <Style x:Key='PTextButton' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
    <Setter Property='Height' Value='28'/>
    <Setter Property='Padding' Value='8,0,10,0'/>
    <Setter Property='FontSize' Value='12'/>
    <Setter Property='Foreground' Value='{DynamicResource PInk2}'/>
  </Style>

  <Style x:Key='PPrimary' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
    <Setter Property='Height' Value='32'/>
    <Setter Property='Padding' Value='14,0'/>
    <Setter Property='Background' Value='{DynamicResource PAccentStrong}'/>
    <Setter Property='Foreground' Value='{DynamicResource POnAccent}'/>
  </Style>

  <Style x:Key='POutline' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
    <Setter Property='Height' Value='32'/>
    <Setter Property='Padding' Value='14,0'/>
    <Setter Property='Background' Value='{DynamicResource PSurface}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource PLineStrong}'/>
    <Setter Property='BorderThickness' Value='1'/>
  </Style>

  <Style x:Key='PToolbarButton' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
    <Setter Property='Height' Value='28'/>
    <Setter Property='Padding' Value='8,0,10,0'/>
    <Setter Property='FontSize' Value='12.5'/>
    <Setter Property='Template'><Setter.Value>" + ButtonTemplate(7) + @"</Setter.Value></Setter>
  </Style>

  <Style x:Key='PPillAccent' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
    <Setter Property='Height' Value='26'/>
    <Setter Property='MinHeight' Value='26'/>
    <Setter Property='Padding' Value='10,0'/>
    <Setter Property='FontSize' Value='12'/>
    <Setter Property='Background' Value='{DynamicResource PAccentTint}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource PAccentBorder}'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Foreground' Value='{DynamicResource PAccentText}'/>
    <Setter Property='Template'><Setter.Value>" + ButtonTemplate(13) + @"</Setter.Value></Setter>
  </Style>

  <Style x:Key='PPillSubtle' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
    <Setter Property='Height' Value='26'/>
    <Setter Property='MinHeight' Value='26'/>
    <Setter Property='Padding' Value='10,0'/>
    <Setter Property='FontSize' Value='12'/>
    <Setter Property='Background' Value='{DynamicResource PSunken}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource PLine}'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Foreground' Value='{DynamicResource PInk2}'/>
    <Setter Property='Template'><Setter.Value>" + ButtonTemplate(13) + @"</Setter.Value></Setter>
  </Style>

  <Style TargetType='TextBox'>
    <Setter Property='Foreground' Value='{DynamicResource PInk}'/>
    <Setter Property='Background' Value='{DynamicResource PSurface}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource PLineStrong}'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Padding' Value='10,6'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='CaretBrush' Value='{DynamicResource PInk}'/>
    <Setter Property='SelectionBrush' Value='{DynamicResource PAccent}'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='TextBox'>
      <Border x:Name='chrome' CornerRadius='8' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' SnapsToDevicePixels='True'>
        <ScrollViewer x:Name='PART_ContentHost' Focusable='False'/>
      </Border>
      <ControlTemplate.Triggers>
        <Trigger Property='IsKeyboardFocusWithin' Value='True'><Setter TargetName='chrome' Property='BorderBrush' Value='{DynamicResource PAccent}'/></Trigger>
        <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.5'/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>

  <Style TargetType='PasswordBox'>
    <Setter Property='Foreground' Value='{DynamicResource PInk}'/>
    <Setter Property='Background' Value='{DynamicResource PSurface}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource PLineStrong}'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Padding' Value='10,6'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='CaretBrush' Value='{DynamicResource PInk}'/>
    <Setter Property='SelectionBrush' Value='{DynamicResource PAccent}'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='PasswordBox'>
      <Border x:Name='chrome' CornerRadius='8' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' SnapsToDevicePixels='True'>
        <ScrollViewer x:Name='PART_ContentHost' Focusable='False'/>
      </Border>
      <ControlTemplate.Triggers>
        <Trigger Property='IsKeyboardFocusWithin' Value='True'><Setter TargetName='chrome' Property='BorderBrush' Value='{DynamicResource PAccent}'/></Trigger>
        <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.5'/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>

  <Style TargetType='RichTextBox'>
    <Setter Property='SelectionBrush' Value='{DynamicResource PAccent}'/>
    <Setter Property='CaretBrush' Value='{DynamicResource PInk}'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
  </Style>

  <Style TargetType='ComboBox'>
    <Setter Property='Foreground' Value='{DynamicResource PInk}'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='MinHeight' Value='32'/>
    <Setter Property='Padding' Value='11,0,30,0'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource PFocus}'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ComboBox'>
      <Grid>
        <ToggleButton Focusable='False' ClickMode='Press' IsChecked='{Binding IsDropDownOpen, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}'>
          <ToggleButton.Template><ControlTemplate TargetType='ToggleButton'>
            <Grid>
              <Border CornerRadius='8' Background='{DynamicResource PSurface}' BorderBrush='{DynamicResource PLineStrong}' BorderThickness='1' SnapsToDevicePixels='True'/>
              <Border x:Name='wash' CornerRadius='8' Background='Transparent'/>
              <TextBlock Text='&#xE70D;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='10' HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,1,12,0' Foreground='{DynamicResource PMuted}'/>
            </Grid>
            <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='wash' Property='Background' Value='{DynamicResource PHover}'/></Trigger></ControlTemplate.Triggers>
          </ControlTemplate></ToggleButton.Template>
        </ToggleButton>
        <ContentPresenter Margin='{TemplateBinding Padding}' VerticalAlignment='Center' HorizontalAlignment='Left' Content='{TemplateBinding SelectionBoxItem}' ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}' IsHitTestVisible='False'/>
        <Popup x:Name='PART_Popup' Placement='Bottom' VerticalOffset='2' HorizontalOffset='-8' IsOpen='{TemplateBinding IsDropDownOpen}' AllowsTransparency='True' Focusable='False' PopupAnimation='Fade'>
          <Grid Margin='8,2,8,14'>
            <Border CornerRadius='10' Background='{DynamicResource POverlay}'><Border.Effect><DropShadowEffect BlurRadius='14' ShadowDepth='3' Direction='270' Opacity='0.16'/></Border.Effect></Border>
            <Border CornerRadius='10' Background='{DynamicResource POverlay}' BorderBrush='{DynamicResource PLine}' BorderThickness='1' Padding='4' MinWidth='{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}'>
              <ScrollViewer MaxHeight='280' CanContentScroll='True'><ItemsPresenter KeyboardNavigation.DirectionalNavigation='Contained'/></ScrollViewer>
            </Border>
          </Grid>
        </Popup>
      </Grid>
      <ControlTemplate.Triggers><Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger></ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>

  <Style TargetType='ComboBoxItem'>
    <Setter Property='Foreground' Value='{DynamicResource PInk}'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='MinHeight' Value='32'/>
    <Setter Property='Padding' Value='10,0'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ComboBoxItem'>
      <Border x:Name='item' CornerRadius='6' Background='Transparent' Padding='{TemplateBinding Padding}' MinHeight='{TemplateBinding MinHeight}'>
        <Grid>
          <ContentPresenter VerticalAlignment='Center' Margin='0,0,24,0'/>
          <TextBlock x:Name='check' Text='&#xE73E;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='12' HorizontalAlignment='Right' VerticalAlignment='Center' Foreground='{DynamicResource PAccentText}' Visibility='Collapsed'/>
        </Grid>
      </Border>
      <ControlTemplate.Triggers>
        <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='item' Property='Background' Value='{DynamicResource PHover}'/></Trigger>
        <Trigger Property='IsSelected' Value='True'><Setter TargetName='check' Property='Visibility' Value='Visible'/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>

  <Style TargetType='CheckBox'>
    <Setter Property='Foreground' Value='{DynamicResource PInk}'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='VerticalContentAlignment' Value='Center'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource PFocus}'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='CheckBox'>
      <Grid Background='Transparent'>
        <Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
        <ContentPresenter VerticalAlignment='Center' RecognizesAccessKey='True'/>
        <Border x:Name='track' Grid.Column='1' Width='36' Height='20' CornerRadius='10' Background='Transparent' BorderBrush='{DynamicResource PMuted}' BorderThickness='1.5' VerticalAlignment='Center' SnapsToDevicePixels='True'>
          <Ellipse x:Name='knob' Width='10' Height='10' Fill='{DynamicResource PInk2}' HorizontalAlignment='Left' VerticalAlignment='Center' Margin='4,0,0,0'/>
        </Border>
      </Grid>
      <ControlTemplate.Triggers>
        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='track' Property='BorderBrush' Value='{DynamicResource PInk2}'/></Trigger>
        <Trigger Property='IsChecked' Value='True'>
          <Setter TargetName='track' Property='Background' Value='{DynamicResource PAccentStrong}'/>
          <Setter TargetName='track' Property='BorderBrush' Value='{DynamicResource PAccentStrong}'/>
          <Setter TargetName='knob' Property='Fill' Value='{DynamicResource POnAccent}'/>
          <Setter TargetName='knob' Property='Width' Value='14'/>
          <Setter TargetName='knob' Property='Height' Value='14'/>
          <Setter TargetName='knob' Property='HorizontalAlignment' Value='Right'/>
          <Setter TargetName='knob' Property='Margin' Value='0,0,1.5,0'/>
        </Trigger>
        <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>

  <Style x:Key='PSettingsTabs' TargetType='TabControl'>
    <Setter Property='TabStripPlacement' Value='Left'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='TabControl'>
      <Grid KeyboardNavigation.TabNavigation='Local'>
        <Grid.ColumnDefinitions><ColumnDefinition Width='196'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions>
        <Border Background='{DynamicResource PSunken}' BorderBrush='{DynamicResource PLine}' BorderThickness='0,0,1,0' CornerRadius='11,0,0,11'>
          <DockPanel>
            <StackPanel DockPanel.Dock='Top' Margin='18,18,16,14'>
              <StackPanel Orientation='Horizontal' VerticalAlignment='Center'>
                <Border Width='3' Height='16' CornerRadius='1.5' Background='{DynamicResource PMarginRule}' Margin='0,0,8,0' VerticalAlignment='Center'/>
                <TextBlock Text='Margin Studio' FontSize='15' FontWeight='SemiBold' FontFamily='Georgia, Cambria, Segoe UI, Microsoft YaHei UI' Foreground='{DynamicResource PInk}' VerticalAlignment='Center'/>
              </StackPanel>
              <TextBlock Text='Quiet Paper · 桌面翻译引擎' FontSize='11' Foreground='{DynamicResource PMuted}' Margin='11,3,0,0'/>
            </StackPanel>
            <StackPanel IsItemsHost='True' Margin='10,2,10,12' KeyboardNavigation.TabIndex='0'/>
          </DockPanel>
        </Border>
        <ContentPresenter Grid.Column='1' x:Name='PART_SelectedContentHost' ContentSource='SelectedContent' Margin='0,0,0,58' KeyboardNavigation.TabIndex='1'/>
      </Grid>
    </ControlTemplate></Setter.Value></Setter>
  </Style>

  <Style TargetType='TabItem'>
    <Setter Property='Foreground' Value='{DynamicResource PInk2}'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource PFocus}'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='TabItem'>
      <Grid Margin='0,0,0,2'>
        <Border x:Name='tab' Height='36' CornerRadius='8' Padding='12,0' Background='Transparent' BorderBrush='Transparent' BorderThickness='1'>
          <ContentPresenter ContentSource='Header' VerticalAlignment='Center' RecognizesAccessKey='True'/>
        </Border>
        <Border x:Name='indicator' Width='3' Height='16' CornerRadius='1.5' Background='{DynamicResource PMarginRule}' HorizontalAlignment='Left' VerticalAlignment='Center' Visibility='Collapsed'/>
      </Grid>
      <ControlTemplate.Triggers>
        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='tab' Property='Background' Value='{DynamicResource PHover}'/></Trigger>
        <Trigger Property='IsSelected' Value='True'>
          <Setter TargetName='tab' Property='Background' Value='{DynamicResource PSurface}'/>
          <Setter TargetName='tab' Property='BorderBrush' Value='{DynamicResource PLine}'/>
          <Setter TargetName='indicator' Property='Visibility' Value='Visible'/>
          <Setter Property='Foreground' Value='{DynamicResource PInk}'/>
        </Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>

  <Style x:Key='PSegment' TargetType='RadioButton'>
    <Setter Property='Foreground' Value='{DynamicResource PInk2}'/>
    <Setter Property='FontSize' Value='12.5'/>
    <Setter Property='Height' Value='28'/>
    <Setter Property='MinWidth' Value='62'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource PFocus}'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RadioButton'>
      <Border x:Name='seg' CornerRadius='6' Background='Transparent' BorderBrush='Transparent' BorderThickness='1' Padding='12,0'>
        <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
      </Border>
      <ControlTemplate.Triggers>
        <Trigger Property='IsMouseOver' Value='True'><Setter Property='Foreground' Value='{DynamicResource PInk}'/></Trigger>
        <Trigger Property='IsChecked' Value='True'>
          <Setter TargetName='seg' Property='Background' Value='{DynamicResource PSurface}'/>
          <Setter TargetName='seg' Property='BorderBrush' Value='{DynamicResource PLine}'/>
          <Setter Property='Foreground' Value='{DynamicResource PInk}'/>
        </Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>

  <Style TargetType='Slider'>
    <Setter Property='Focusable' Value='True'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Slider'>
      <Grid Height='22' Background='Transparent'>
        <Border Height='4' CornerRadius='2' Background='{DynamicResource PLineStrong}' VerticalAlignment='Center'/>
        <Track x:Name='PART_Track' Orientation='Horizontal' Minimum='{TemplateBinding Minimum}' Maximum='{TemplateBinding Maximum}' Value='{Binding Value, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}'>
          <Track.DecreaseRepeatButton><RepeatButton Command='{x:Static Slider.DecreaseLarge}' Focusable='False'>
            <RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Grid Background='Transparent'><Border Height='4' CornerRadius='2' Background='{DynamicResource PAccent}' VerticalAlignment='Center'/></Grid></ControlTemplate></RepeatButton.Template>
          </RepeatButton></Track.DecreaseRepeatButton>
          <Track.IncreaseRepeatButton><RepeatButton Command='{x:Static Slider.IncreaseLarge}' Focusable='False'>
            <RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></RepeatButton.Template>
          </RepeatButton></Track.IncreaseRepeatButton>
          <Track.Thumb><Thumb Focusable='False' Width='16' Height='16'>
            <Thumb.Template><ControlTemplate TargetType='Thumb'>
              <Grid>
                <Ellipse x:Name='halo' Fill='{DynamicResource PAccentTint}' Margin='-3' Visibility='Collapsed'/>
                <Ellipse Fill='White' Stroke='#40000000' StrokeThickness='1'/>
              </Grid>
              <ControlTemplate.Triggers>
                <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='halo' Property='Visibility' Value='Visible'/></Trigger>
                <Trigger Property='IsDragging' Value='True'><Setter TargetName='halo' Property='Visibility' Value='Visible'/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate></Thumb.Template>
          </Thumb></Track.Thumb>
        </Track>
      </Grid>
    </ControlTemplate></Setter.Value></Setter>
  </Style>

  <Style TargetType='ScrollBar'>
    <Setter Property='Width' Value='10'/>
    <Setter Property='MinWidth' Value='0'/>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'>
      <Grid Background='Transparent'>
        <Track x:Name='PART_Track' IsDirectionReversed='True' Orientation='{TemplateBinding Orientation}' Minimum='{TemplateBinding Minimum}' Maximum='{TemplateBinding Maximum}' ViewportSize='{TemplateBinding ViewportSize}' Value='{Binding Value, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}'>
          <Track.DecreaseRepeatButton><RepeatButton x:Name='decrease' Command='{x:Static ScrollBar.PageUpCommand}' Focusable='False'><RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></RepeatButton.Template></RepeatButton></Track.DecreaseRepeatButton>
          <Track.Thumb><Thumb x:Name='thumb' MinHeight='24' Focusable='False'><Thumb.Template><ControlTemplate TargetType='Thumb'>
            <Border x:Name='grip' Background='{DynamicResource PMuted}' CornerRadius='3' Margin='2' Opacity='0.32'/>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='grip' Property='Opacity' Value='0.60'/></Trigger>
              <Trigger Property='IsDragging' Value='True'><Setter TargetName='grip' Property='Opacity' Value='0.78'/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
          <Track.IncreaseRepeatButton><RepeatButton x:Name='increase' Command='{x:Static ScrollBar.PageDownCommand}' Focusable='False'><RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></RepeatButton.Template></RepeatButton></Track.IncreaseRepeatButton>
        </Track>
      </Grid>
      <ControlTemplate.Triggers>
        <Trigger Property='Orientation' Value='Horizontal'>
          <Setter Property='Width' Value='Auto'/>
          <Setter Property='Height' Value='10'/>
          <Setter TargetName='PART_Track' Property='IsDirectionReversed' Value='False'/>
          <Setter TargetName='thumb' Property='MinHeight' Value='0'/>
          <Setter TargetName='thumb' Property='MinWidth' Value='24'/>
          <Setter TargetName='decrease' Property='Command' Value='{x:Static ScrollBar.PageLeftCommand}'/>
          <Setter TargetName='increase' Property='Command' Value='{x:Static ScrollBar.PageRightCommand}'/>
        </Trigger>
        <Trigger Property='IsEnabled' Value='False'><Setter TargetName='thumb' Property='Opacity' Value='0'/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>

  <Style TargetType='ToolTip'>
    <Setter Property='Foreground' Value='{DynamicResource PSurface}'/>
    <Setter Property='Background' Value='{DynamicResource PInk}'/>
    <Setter Property='FontSize' Value='12'/>
    <Setter Property='Padding' Value='8,5'/>
    <Setter Property='HasDropShadow' Value='False'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ToolTip'>
      <Border CornerRadius='6' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
        <ContentPresenter TextElement.Foreground='{TemplateBinding Foreground}'/>
      </Border>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
</ResourceDictionary>";
    }
  }
}
