using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SheetMerge.Core;

namespace SheetMerge.Revit.Shared
{
    /// <summary>Pre-flight modal: lists problems with sheet, explanation and fix. Continue is disabled for blocking errors.</summary>
    public partial class PreflightWindow : Window
    {
        public PreflightWindow(List<PreflightIssue> issues, Window owner)
        {
            InitializeComponent();
            Owner = owner;

            bool hasError = false;
            if (issues != null)
            {
                for (int i = 0; i < issues.Count; i++)
                {
                    PreflightIssue issue = issues[i];
                    if (issue == null) continue;
                    if (issue.Severity == IssueSeverity.Error) hasError = true;
                    IssuesPanel.Children.Add(BuildRow(issue));
                }
            }
            ContinueButton.IsEnabled = !hasError;
            if (hasError)
            {
                IntroText.Text = "These problems block the export. Fix them, then go Back and try again.";
            }
        }

        private Border BuildRow(PreflightIssue issue)
        {
            bool isError = issue.Severity == IssueSeverity.Error;
            StackPanel content = new StackPanel();

            StackPanel header = new StackPanel();
            header.Orientation = Orientation.Horizontal;
            TextBlock icon = new TextBlock();
            icon.Text = isError ? "✕ " : "⚠ ";
            icon.FontWeight = FontWeights.Bold;
            icon.Foreground = new SolidColorBrush(isError ? Color.FromRgb(0xBA, 0x1A, 0x1A) : Color.FromRgb(0xB7, 0x79, 0x1F));
            header.Children.Add(icon);

            TextBlock title = new TextBlock();
            title.Text = (!string.IsNullOrEmpty(issue.SheetNumber) ? issue.SheetNumber + " — " : string.Empty) + issue.Title;
            title.FontWeight = FontWeights.SemiBold;
            title.TextWrapping = TextWrapping.Wrap;
            header.Children.Add(title);
            content.Children.Add(header);

            if (!string.IsNullOrEmpty(issue.Detail))
            {
                TextBlock detail = new TextBlock();
                detail.Text = issue.Detail;
                detail.TextWrapping = TextWrapping.Wrap;
                detail.Foreground = new SolidColorBrush(Color.FromRgb(0x3B, 0x44, 0x53));
                detail.Margin = new Thickness(22, 3, 0, 0);
                content.Children.Add(detail);
            }
            if (!string.IsNullOrEmpty(issue.Fix))
            {
                TextBlock fix = new TextBlock();
                fix.Text = "Fix: " + issue.Fix;
                fix.TextWrapping = TextWrapping.Wrap;
                fix.Foreground = new SolidColorBrush(Color.FromRgb(0x58, 0x61, 0x74));
                fix.Margin = new Thickness(22, 2, 0, 0);
                content.Children.Add(fix);
            }

            Border border = new Border();
            border.Background = new SolidColorBrush(Colors.White);
            border.BorderBrush = new SolidColorBrush(Color.FromRgb(0xDC, 0xE2, 0xF0));
            border.BorderThickness = new Thickness(1);
            border.CornerRadius = new CornerRadius(10);
            border.Padding = new Thickness(12);
            border.Margin = new Thickness(0, 0, 0, 8);
            border.Child = content;
            return border;
        }

        private void Back_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void Continue_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
            Close();
        }
    }
}
