using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SheetMerge.Revit.Shared
{
    /// <summary>Tiny modal text prompt (used for "Save preset"). Built in code to keep dialogs simple and robust.</summary>
    public static class PromptWindow
    {
        public static string Ask(Window owner, string title, string label, string defaultValue)
        {
            Window window = new Window();
            window.Title = title;
            window.Width = 380;
            window.Height = 170;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            window.ShowInTaskbar = false;
            window.ResizeMode = ResizeMode.NoResize;
            if (owner != null) window.Owner = owner;
            window.Background = new SolidColorBrush(Color.FromRgb(0xE8, 0xEF, 0xFD));
            window.FontFamily = new FontFamily("Inter, Segoe UI");
            window.FontSize = 13;

            StackPanel panel = new StackPanel();
            panel.Margin = new Thickness(18);

            TextBlock labelBlock = new TextBlock();
            labelBlock.Text = label;
            labelBlock.Margin = new Thickness(0, 0, 0, 8);
            panel.Children.Add(labelBlock);

            TextBox textBox = new TextBox();
            textBox.Text = defaultValue ?? string.Empty;
            textBox.Height = 32;
            textBox.VerticalContentAlignment = VerticalAlignment.Center;
            textBox.Padding = new Thickness(8, 0, 8, 0);
            panel.Children.Add(textBox);

            StackPanel buttons = new StackPanel();
            buttons.Orientation = Orientation.Horizontal;
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            buttons.Margin = new Thickness(0, 14, 0, 0);

            Button cancel = new Button();
            cancel.Content = "Cancel";
            cancel.Height = 32;
            cancel.Padding = new Thickness(16, 0, 16, 0);
            cancel.Margin = new Thickness(0, 0, 10, 0);
            cancel.Click += delegate { window.DialogResult = false; window.Close(); };
            buttons.Children.Add(cancel);

            Button ok = new Button();
            ok.Content = "Save";
            ok.Height = 32;
            ok.Padding = new Thickness(18, 0, 18, 0);
            ok.IsDefault = true;
            ok.Click += delegate { window.DialogResult = true; window.Close(); };
            buttons.Children.Add(ok);

            panel.Children.Add(buttons);
            window.Content = panel;

            window.Loaded += delegate
            {
                textBox.Focus();
                textBox.SelectAll();
            };

            bool? result = window.ShowDialog();
            return result == true ? textBox.Text : null;
        }
    }
}
