using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    /// <summary>
    /// The window's colors and control styles. Everything is set explicitly, so NinjaTrader's skins, which style plain
    /// controls application-wide, cannot leave it half light and half dark.
    /// </summary>
    internal static class Theme
    {
        // Frozen, so windows on different threads can share them
        public static readonly Brush Outer      = Solid(0x2D, 0x2D, 0x30);
        public static readonly Brush Panel      = Solid(0x1E, 0x1E, 0x1E);
        public static readonly Brush Head       = Solid(0x26, 0x26, 0x28);
        public static readonly Brush Line       = Solid(0x43, 0x43, 0x49);
        public static readonly Brush InputLine  = Solid(0x5A, 0x5A, 0x62);
        public static readonly Brush Input      = Solid(0x3A, 0x3A, 0x41);
        public static readonly Brush Text       = Solid(0xDC, 0xDC, 0xDC);
        public static readonly Brush Dim        = Solid(0xA3, 0xA3, 0xAA);
        public static readonly Brush Blue       = Solid(0x3B, 0x9D, 0xFF);
        public static readonly Brush Selected   = Solid(0x26, 0x30, 0x3B);
        public static readonly Brush Chosen     = Solid(0x1A, 0x52, 0x7F);
        public static readonly Brush Green      = Solid(0x45, 0xD1, 0x5A);
        public static readonly Brush GreenBack  = Solid(0x17, 0x3D, 0x20);
        public static readonly Brush SwitchOn   = Solid(0x17, 0x63, 0x2A);
        public static readonly Brush Amber      = Solid(0xFF, 0xC8, 0x3D);
        public static readonly Brush AmberBack  = Solid(0x4A, 0x3C, 0x0B);
        public static readonly Brush BlueText   = Solid(0x9C, 0xCE, 0xFF);
        public static readonly Brush BlueBack   = Solid(0x17, 0x34, 0x50);
        public static readonly Brush Gray       = Solid(0x77, 0x77, 0x7E);
        public static readonly Brush GrayBack   = Solid(0x39, 0x39, 0x3E);
        public static readonly Brush Red        = Solid(0xFF, 0x70, 0x70);
        public static readonly Brush Veil       = Solid(0x00, 0x00, 0x00, 0xAA);

        private static Brush Solid(byte r, byte g, byte b, byte a = 0xFF)
        {
            Brush brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        #region Text

        public static TextBlock Label(string text, Brush color = null, bool bold = false)
        {
            return new TextBlock
            {
                Text = text,
                Foreground = color ?? Text,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 13,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        public static Border Pill(string text, Brush color, Brush back)
        {
            return new Border
            {
                Background = back,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 2, 10, 2),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = Label(text, color)
            };
        }

        /// <summary>A group's copying state, with Out of Sync beside it if it is.</summary>
        public static List<Border> StatusPills(CopyStatus st, bool resetting)
        {
            List<Border> pills = new List<Border>
            {
                st.Copying ? Pill("Copying", Green, GreenBack)
                    : st.Enabling ? Pill("Enabling\u2026", BlueText, BlueBack)
                    : resetting ? Pill("RESET running", BlueText, BlueBack)
                    : Pill("Off", Text, GrayBack)
            };
            if (st.OutOfSync) pills.Add(Pill("\u26A0 Out of Sync", Amber, AmberBack));
            return pills;
        }

        #endregion

        #region Controls

        public static Button Button(string text)
        {
            Button b = new Button { Content = text, Padding = new Thickness(13, 4, 13, 4), MinHeight = 28 };
            Apply(b, Outer, InputLine);
            b.Template = Flat(typeof(Button), 2);
            return b;
        }

        /// <summary>Text only, underlined.</summary>
        public static Button Link(string text)
        {
            Button b = Button(null);
            TextBlock t = Label(text, Blue);
            t.TextDecorations = TextDecorations.Underline;
            b.Content = t;
            b.Background = Brushes.Transparent;
            b.BorderBrush = Brushes.Transparent;
            b.Padding = new Thickness(2, 0, 2, 0);
            b.MinHeight = 0;
            return b;
        }

        /// <summary>A tab's header. Show which one is chosen with SelectTab.</summary>
        public static Button Tab(string text)
        {
            Button b = Button(text);
            b.Padding = new Thickness(18, 6, 18, 6);
            b.FontWeight = FontWeights.SemiBold;
            b.BorderThickness = new Thickness(0, 2, 0, 0);
            return b;
        }

        public static void SelectTab(Button tab, bool selected)
        {
            tab.Background = selected ? Panel : Brushes.Transparent;
            tab.BorderBrush = selected ? Blue : Brushes.Transparent;
            tab.Foreground = selected ? Text : Dim;
        }

        /// <summary>A list that draws only the rows in view, so it can hold many.</summary>
        public static ListBox List()
        {
            ListBox l = new ListBox { SelectionMode = SelectionMode.Extended };
            Apply(l, Panel, Line);
            l.BorderThickness = new Thickness(0);
            VirtualizingPanel.SetVirtualizationMode(l, VirtualizationMode.Recycling);
            FrameworkElementFactory scroll = new FrameworkElementFactory(typeof(ScrollViewer), "scroll");
            scroll.SetValue(ScrollViewer.CanContentScrollProperty, true);
            scroll.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            scroll.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            scroll.SetValue(UIElement.FocusableProperty, false);
            scroll.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
            l.Template = new ControlTemplate(typeof(ListBox)) { VisualTree = scroll };

            FrameworkElementFactory item = new FrameworkElementFactory(typeof(Border), "item");
            item.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            item.SetValue(Border.PaddingProperty, new Thickness(8, 1, 8, 1));
            item.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
            ControlTemplate itemTemplate = new ControlTemplate(typeof(ListBoxItem)) { VisualTree = item };
            Trigger chosen = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            chosen.Setters.Add(new Setter(Border.BackgroundProperty, Chosen, "item"));
            itemTemplate.Triggers.Add(chosen);
            Style itemStyle = new Style(typeof(ListBoxItem));
            itemStyle.Setters.Add(new Setter(Control.TemplateProperty, itemTemplate));
            itemStyle.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
            l.ItemContainerStyle = itemStyle;
            return l;
        }

        public static TextBox TextBox()
        {
            TextBox t = new TextBox
            {
                Height = 28,
                Padding = new Thickness(5, 0, 5, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                CaretBrush = Text
            };
            Apply(t, Input, InputLine);

            FrameworkElementFactory host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
            host.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            FrameworkElementFactory border = BoxFactory(2);
            border.AppendChild(host);
            ControlTemplate template = new ControlTemplate(typeof(TextBox)) { VisualTree = border };
            AddStateTriggers(template);
            t.Template = template;
            return t;
        }

        public static CheckBox CheckBox(object content)
        {
            CheckBox c = new CheckBox { Content = content, VerticalAlignment = VerticalAlignment.Center };
            Apply(c, Input, InputLine);

            FrameworkElementFactory mark = new FrameworkElementFactory(typeof(Path), "mark");
            mark.SetValue(Path.DataProperty, Geometry.Parse("M 3,7 L 6,10 L 11,4"));
            mark.SetValue(Shape.StrokeProperty, Brushes.White);
            mark.SetValue(Shape.StrokeThicknessProperty, 2.0);
            mark.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
            FrameworkElementFactory box = BoxFactory(2);
            box.SetValue(FrameworkElement.WidthProperty, 16.0);
            box.SetValue(FrameworkElement.HeightProperty, 16.0);
            box.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            box.AppendChild(mark);

            FrameworkElementFactory text = new FrameworkElementFactory(typeof(ContentPresenter));
            text.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 0, 0, 0));
            text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            FrameworkElementFactory row = new FrameworkElementFactory(typeof(StackPanel));
            row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            row.SetValue(System.Windows.Controls.Panel.BackgroundProperty, Brushes.Transparent);     // clickable between box and text
            row.AppendChild(box);
            row.AppendChild(text);

            ControlTemplate template = new ControlTemplate(typeof(CheckBox)) { VisualTree = row };
            Trigger on = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
            on.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "mark"));
            on.Setters.Add(new Setter(Border.BackgroundProperty, Chosen, "box"));
            on.Setters.Add(new Setter(Border.BorderBrushProperty, Blue, "box"));
            template.Triggers.Add(on);
            AddStateTriggers(template);
            c.Template = template;
            return c;
        }

        public static ComboBox ComboBox()
        {
            ComboBox c = new ComboBox { Height = 28, Padding = new Thickness(7, 0, 24, 0), MaxDropDownHeight = 300 };
            Apply(c, Input, InputLine);

            // The whole box is one button that opens the list, with the chosen text drawn over it
            FrameworkElementFactory open = new FrameworkElementFactory(typeof(ToggleButton));
            open.SetValue(UIElement.FocusableProperty, false);
            open.SetValue(ButtonBase.ClickModeProperty, ClickMode.Press);
            open.SetBinding(ToggleButton.IsCheckedProperty, new Binding("IsDropDownOpen") { RelativeSource = RelativeSource.TemplatedParent, Mode = BindingMode.TwoWay });
            FrameworkElementFactory clear = new FrameworkElementFactory(typeof(Border));
            clear.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            open.SetValue(Control.TemplateProperty, new ControlTemplate(typeof(ToggleButton)) { VisualTree = clear });

            FrameworkElementFactory chosen = new FrameworkElementFactory(typeof(ContentPresenter));
            chosen.SetValue(UIElement.IsHitTestVisibleProperty, false);
            chosen.SetValue(ContentPresenter.ContentProperty, new TemplateBindingExtension(System.Windows.Controls.ComboBox.SelectionBoxItemProperty));
            chosen.SetValue(FrameworkElement.MarginProperty, new TemplateBindingExtension(Control.PaddingProperty));
            chosen.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

            FrameworkElementFactory arrow = new FrameworkElementFactory(typeof(Path));
            arrow.SetValue(Path.DataProperty, Geometry.Parse("M 0,0 L 4,4 L 8,0"));
            arrow.SetValue(Shape.StrokeProperty, Text);
            arrow.SetValue(Shape.StrokeThicknessProperty, 1.6);
            arrow.SetValue(UIElement.IsHitTestVisibleProperty, false);
            arrow.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
            arrow.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            arrow.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 9, 0));

            FrameworkElementFactory scroll = new FrameworkElementFactory(typeof(ScrollViewer));
            scroll.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
            FrameworkElementFactory list = new FrameworkElementFactory(typeof(Border));
            list.SetValue(Border.BackgroundProperty, Outer);
            list.SetValue(Border.BorderBrushProperty, InputLine);
            list.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            list.SetValue(FrameworkElement.MinWidthProperty, new TemplateBindingExtension(FrameworkElement.ActualWidthProperty));
            list.SetValue(FrameworkElement.MaxHeightProperty, new TemplateBindingExtension(System.Windows.Controls.ComboBox.MaxDropDownHeightProperty));
            list.AppendChild(scroll);
            FrameworkElementFactory popup = new FrameworkElementFactory(typeof(Popup), "PART_Popup");
            popup.SetValue(Popup.PlacementProperty, PlacementMode.Bottom);
            popup.SetValue(Popup.AllowsTransparencyProperty, true);
            popup.SetBinding(Popup.IsOpenProperty, new Binding("IsDropDownOpen") { RelativeSource = RelativeSource.TemplatedParent });
            popup.AppendChild(list);

            FrameworkElementFactory grid = new FrameworkElementFactory(typeof(Grid));
            grid.AppendChild(BoxFactory(2));
            grid.AppendChild(open);
            grid.AppendChild(chosen);
            grid.AppendChild(arrow);
            grid.AppendChild(popup);
            ControlTemplate template = new ControlTemplate(typeof(ComboBox)) { VisualTree = grid };
            AddStateTriggers(template);
            c.Template = template;

            FrameworkElementFactory item = new FrameworkElementFactory(typeof(Border), "item");
            item.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            item.SetValue(Border.PaddingProperty, new Thickness(7, 4, 7, 4));
            item.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
            ControlTemplate itemTemplate = new ControlTemplate(typeof(ComboBoxItem)) { VisualTree = item };
            Trigger over = new Trigger { Property = ComboBoxItem.IsHighlightedProperty, Value = true };
            over.Setters.Add(new Setter(Border.BackgroundProperty, Chosen, "item"));
            itemTemplate.Triggers.Add(over);
            Style itemStyle = new Style(typeof(ComboBoxItem));
            itemStyle.Setters.Add(new Setter(Control.TemplateProperty, itemTemplate));
            itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, Text));
            c.ItemContainerStyle = itemStyle;
            return c;
        }

        /// <summary>A template that draws only the button's own colors, with a blue edge on hover and focus.</summary>
        public static ControlTemplate Flat(System.Type type, double radius)
        {
            FrameworkElementFactory content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(FrameworkElement.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
            content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            FrameworkElementFactory border = BoxFactory(radius);
            border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            border.AppendChild(content);
            ControlTemplate template = new ControlTemplate(type) { VisualTree = border };
            AddStateTriggers(template);
            return template;
        }

        // Local values win over any skin's style. The empty style stops the skin's own triggers.
        private static void Apply(Control c, Brush back, Brush line)
        {
            c.Style = new Style(c.GetType());
            c.FocusVisualStyle = null;          // the box edge shows the focus
            c.Background = back;
            c.BorderBrush = line;
            c.BorderThickness = new Thickness(1);
            c.Foreground = Text;
            c.FontFamily = new FontFamily("Segoe UI");
            c.FontSize = 13;
        }

        private static FrameworkElementFactory BoxFactory(double radius)
        {
            FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border), "box");
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            return border;
        }

        private static void AddStateTriggers(ControlTemplate template)
        {
            foreach (DependencyProperty p in new[] { UIElement.IsMouseOverProperty, UIElement.IsKeyboardFocusWithinProperty })
            {
                Trigger t = new Trigger { Property = p, Value = true };
                t.Setters.Add(new Setter(Border.BorderBrushProperty, Blue, "box"));
                template.Triggers.Add(t);
            }
            Trigger off = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            off.Setters.Add(new Setter(UIElement.OpacityProperty, 0.5));
            template.Triggers.Add(off);
        }

        #endregion

        #region Layout

        public static Border Box(UIElement child)
        {
            return new Border { Background = Panel, BorderBrush = Line, BorderThickness = new Thickness(1), Child = child };
        }

        public static ScrollViewer Scroll(UIElement child)
        {
            return new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = child
            };
        }

        public static void Place(Grid grid, UIElement child, int row, int column)
        {
            Grid.SetRow(child, row);
            Grid.SetColumn(child, column);
            grid.Children.Add(child);
        }

        #endregion
    }
}
