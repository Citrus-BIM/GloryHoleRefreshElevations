using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GloryHoleRefreshElevations
{
    public partial class GloryHoleRefreshElevationsWPF : Window
    {
        private GloryHoleRefreshElevationsSettings _settings;
        private bool _isInitialized;

        public string RoundHolesPositionButtonName = "radioButton_RoundHolesPositionYes";
        public double RoundHolePositionIncrement;
        public string RoundHolesLocationButtonName = "radioButton_RoundHolesLocationNo";
        public double RoundHoleLocationIncrement;
        public string RefreshElevationsOptionButtonName = "rbt_AllProject";

        // These options apply only to this command invocation and never enter the updater settings.
        public bool RebindToLevels { get; private set; }
        public bool RebindToSelectedLevel { get; private set; }
        public string SelectedRebindLevelUniqueId { get; private set; } = string.Empty;

        public GloryHoleRefreshElevationsWPF() : this(Array.Empty<RebindLevel>())
        {
        }

        internal GloryHoleRefreshElevationsWPF(IReadOnlyList<RebindLevel> levels)
        {
            _settings = GloryHoleRefreshElevationsSettings.GetSettings();
            InitializeComponent();
            MaxHeight = Math.Max(280, SystemParameters.WorkArea.Height);

            comboBox_RebindLevel.ItemsSource = (levels ?? Array.Empty<RebindLevel>())
                .OrderBy(level => level.ProjectElevation)
                .ThenBy(level => level.Name)
                .ToList();

            if (_settings != null)
            {
                rbt_SelectedItems.IsChecked = _settings.RefreshElevationsOptionButtonName == "rbt_SelectedItems";
                rbt_AllProject.IsChecked = rbt_SelectedItems.IsChecked != true;

                checkBox_RoundHolesPosition.IsChecked =
                    _settings.RoundHolesPositionButtonName == "radioButton_RoundHolesPositionYes";
                textBox_RoundHolePositionIncrement.Text =
                    string.IsNullOrWhiteSpace(_settings.RoundHolePositionIncrementValue)
                        ? "5"
                        : _settings.RoundHolePositionIncrementValue;

                checkBox_RoundHolesLocation.IsChecked =
                    _settings.RoundHolesLocationButtonName == "radioButton_RoundHolesLocationYes";
                textBox_RoundHoleLocationIncrement.Text =
                    string.IsNullOrWhiteSpace(_settings.RoundHoleLocationIncrementValue)
                        ? "5"
                        : _settings.RoundHoleLocationIncrementValue;

                checkBox_UpdaterOn.IsChecked = _settings.UpdaterOn;
            }

            _isInitialized = true;
            UpdateRoundingControls();
            UpdateRebindControls();
        }

        private void btn_Ok_Click(object sender, RoutedEventArgs e)
        {
            if (TrySaveSettings())
                DialogResult = true;
        }

        private void btn_Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        private void RoundHolesOption_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitialized)
            {
                UpdateRoundingControls();
                ClearValidation();
            }
        }

        private void NumericInput_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isInitialized)
                return;

            if (sender is TextBox box)
                box.ClearValue(Border.BorderBrushProperty);

            ClearValidation();
        }

        private void UpdateRoundingControls()
        {
            Brush subtle = (Brush)FindResource("SubtleTextLocalBrush");
            Brush muted = (Brush)FindResource("MutedTextBrush");

            bool positionEnabled = checkBox_RoundHolesPosition.IsChecked == true;
            RoundHolesPositionButtonName = positionEnabled
                ? "radioButton_RoundHolesPositionYes"
                : "radioButton_RoundHolesPositionNo";
            textBox_RoundHolePositionIncrement.IsEnabled = positionEnabled;
            label_RoundHolePositionMM.Foreground = positionEnabled ? subtle : muted;
            if (!positionEnabled)
                textBox_RoundHolePositionIncrement.ClearValue(Border.BorderBrushProperty);

            bool locationEnabled = checkBox_RoundHolesLocation.IsChecked == true;
            RoundHolesLocationButtonName = locationEnabled
                ? "radioButton_RoundHolesLocationYes"
                : "radioButton_RoundHolesLocationNo";
            textBox_RoundHoleLocationIncrement.IsEnabled = locationEnabled;
            label_RoundHoleLocationMM.Foreground = locationEnabled ? subtle : muted;
            if (!locationEnabled)
                textBox_RoundHoleLocationIncrement.ClearValue(Border.BorderBrushProperty);
        }

        private void RefreshScope_Checked(object sender, RoutedEventArgs e)
        {
            if (_isInitialized)
            {
                UpdateRebindControls();
                ClearValidation();
            }
        }

        private void RebindToLevels_Changed(object sender, RoutedEventArgs e)
        {
            if (!_isInitialized)
                return;

            UpdateRebindControls();
            ClearValidation();
        }

        private void RebindMode_Checked(object sender, RoutedEventArgs e)
        {
            if (_isInitialized)
            {
                UpdateRebindControls();
                ClearValidation();
            }
        }

        private void RebindLevel_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitialized)
                ClearValidation();
        }

        private void UpdateRebindControls()
        {
            bool rebind = checkBox_RebindToLevels.IsChecked == true;
            bool selectedScope = rbt_SelectedItems.IsChecked == true;
            bool canChooseLevel = OpeningRecreationUiPolicy.CanChooseLevel(rebind, selectedScope);

            panel_RebindDetails.Visibility = rebind ? Visibility.Visible : Visibility.Collapsed;
            rbt_RebindAutomatically.IsEnabled = rebind;
            rbt_RebindSelectedLevel.IsEnabled = canChooseLevel;

            if (!canChooseLevel)
            {
                // The scope guard also normalizes stale/restored selections before acceptance.
                rbt_RebindAutomatically.IsChecked = true;
                comboBox_RebindLevel.SelectedIndex = -1;
            }

            bool manual = canChooseLevel && rbt_RebindSelectedLevel.IsChecked == true;
            textBlock_RebindScopeHint.Visibility =
                rebind && !selectedScope ? Visibility.Visible : Visibility.Collapsed;
            panel_RebindLevel.Visibility = manual ? Visibility.Visible : Visibility.Collapsed;
            comboBox_RebindLevel.IsEnabled = manual;
            textBlock_RebindWarning.Visibility = rebind ? Visibility.Visible : Visibility.Collapsed;
        }

        private bool TrySaveSettings()
        {
            UpdateRoundingControls();
            UpdateRebindControls();
            ClearValidation();

            if (!TryReadIncrement(
                textBox_RoundHolePositionIncrement,
                _settings?.RoundHolePositionIncrementValue,
                out double positionIncrement))
            {
                return false;
            }

            if (!TryReadIncrement(
                textBox_RoundHoleLocationIncrement,
                _settings?.RoundHoleLocationIncrementValue,
                out double locationIncrement))
            {
                return false;
            }

            bool rebind = checkBox_RebindToLevels.IsChecked == true;
            bool manual = rebind
                && rbt_SelectedItems.IsChecked == true
                && rbt_RebindSelectedLevel.IsChecked == true;
            RebindLevel? selectedLevel = comboBox_RebindLevel.SelectedItem as RebindLevel;
            if (manual && selectedLevel == null)
            {
                ShowValidation("Выберите целевой уровень для перепривязки.", null);
                comboBox_RebindLevel.Focus();
                return false;
            }

            RefreshElevationsOptionButtonName = rbt_SelectedItems.IsChecked == true
                ? "rbt_SelectedItems"
                : "rbt_AllProject";

            var settings = new GloryHoleRefreshElevationsSettings
            {
                RefreshElevationsOptionButtonName = RefreshElevationsOptionButtonName,
                RoundHolesPositionButtonName = RoundHolesPositionButtonName,
                RoundHolePositionIncrementValue = textBox_RoundHolePositionIncrement.Text,
                RoundHolesLocationButtonName = RoundHolesLocationButtonName,
                RoundHoleLocationIncrementValue = textBox_RoundHoleLocationIncrement.Text,
                UpdaterOn = checkBox_UpdaterOn.IsChecked == true
            };

            try
            {
                settings.SaveSettings();
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is InvalidOperationException)
            {
                // Keep command usable even if the plugin directory is read-only.
            }

            _settings = settings;
            RoundHolePositionIncrement = positionIncrement;
            RoundHoleLocationIncrement = locationIncrement;
            RebindToLevels = rebind;
            RebindToSelectedLevel = manual;
            SelectedRebindLevelUniqueId = manual ? selectedLevel!.UniqueId : string.Empty;
            return true;
        }

        private bool TryReadIncrement(TextBox input, string? previousValue, out double increment)
        {
            if (TryParsePositiveIncrement(input.Text, out increment))
            {
                // The automatic updater reads this XML using the current culture.
                input.Text = increment.ToString(CultureInfo.CurrentCulture);
                return true;
            }

            if (input.IsEnabled)
            {
                ShowValidation($"Шаг округления должен быть от {RefreshGeometryRules.MinIncrementMm.ToString(CultureInfo.CurrentCulture)} до {RefreshGeometryRules.MaxIncrementMm.ToString(CultureInfo.CurrentCulture)} мм.", input);
                return false;
            }

            // A disabled rounding field must not block the operation or persist an invalid value.
            if (!TryParsePositiveIncrement(previousValue, out increment))
                increment = 5;

            input.Text = increment.ToString(CultureInfo.CurrentCulture);
            return true;
        }

        private static bool TryParsePositiveIncrement(string? text, out double increment)
        {
            return double.TryParse(
                (text ?? string.Empty).Trim().Replace(',', '.'),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out increment)
                && RefreshGeometryRules.IsValidIncrementMm(increment);
        }

        private void ShowValidation(string message, TextBox? invalidInput)
        {
            ValidationText.Text = message;
            ValidationBanner.Visibility = Visibility.Visible;

            if (invalidInput != null)
            {
                invalidInput.BorderBrush = (Brush)FindResource("DangerBorderBrush");
                invalidInput.Focus();
                invalidInput.SelectAll();
            }
        }

        private void ClearValidation()
        {
            ValidationBanner.Visibility = Visibility.Collapsed;
            ValidationText.Text = string.Empty;
            textBox_RoundHolePositionIncrement.ClearValue(Border.BorderBrushProperty);
            textBox_RoundHoleLocationIncrement.ClearValue(Border.BorderBrushProperty);
        }
    }
}
