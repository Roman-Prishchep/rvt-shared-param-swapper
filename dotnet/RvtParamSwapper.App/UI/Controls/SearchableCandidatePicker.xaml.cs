using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using RvtParamSwapper.Core.Services;

namespace RvtParamSwapper.App.UI.Controls
{
    public partial class SearchableCandidatePicker : UserControl
    {
        public static readonly DependencyProperty ItemsSourceProperty =
            DependencyProperty.Register(
                nameof(ItemsSource),
                typeof(IEnumerable<CandidateOption>),
                typeof(SearchableCandidatePicker),
                new PropertyMetadata(null, OnItemsSourceChanged));

        public static readonly DependencyProperty SelectedItemProperty =
            DependencyProperty.Register(
                nameof(SelectedItem),
                typeof(CandidateOption),
                typeof(SearchableCandidatePicker),
                new FrameworkPropertyMetadata(
                    null,
                    FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                    OnSelectedItemChanged));

        private readonly ObservableCollection<CandidateOption> _filteredCandidates =
            new ObservableCollection<CandidateOption>();

        private CandidateOption? _subscribedSelectedItem;
        private INotifyCollectionChanged? _subscribedCollection;
        private TextBlock? _selectedDisplayBlock;
        private bool _isSuppressingSearchChange;

        public SearchableCandidatePicker()
        {
            InitializeComponent();
            LstCandidates.ItemsSource = _filteredCandidates;
            DataContextChanged += OnPickerDataContextChanged;
            Loaded += OnPickerLoaded;
            Unloaded += OnPickerUnloaded;
        }

        public IEnumerable<CandidateOption>? ItemsSource
        {
            get => (IEnumerable<CandidateOption>?)GetValue(ItemsSourceProperty);
            set => SetValue(ItemsSourceProperty, value);
        }

        public CandidateOption? SelectedItem
        {
            get => (CandidateOption?)GetValue(SelectedItemProperty);
            set => SetValue(SelectedItemProperty, value);
        }

        private static void OnItemsSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is SearchableCandidatePicker picker)
            {
                picker.HandleItemsSourceChanged(e.OldValue as IEnumerable<CandidateOption>, e.NewValue as IEnumerable<CandidateOption>);
            }
        }

        private static void OnSelectedItemChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is SearchableCandidatePicker picker)
            {
                picker.HandleSelectedItemChanged(e.OldValue as CandidateOption, e.NewValue as CandidateOption);
            }
        }

        private void OnPickerLoaded(object sender, RoutedEventArgs e)
        {
            RootButton.ApplyTemplate();
            _selectedDisplayBlock = RootButton.Template.FindName("TxtSelectedDisplay", RootButton) as TextBlock;
            UpdateSelectedDisplay();
        }

        private void OnPickerUnloaded(object sender, RoutedEventArgs e)
        {
            ClosePopupAndClearSearch();
            UnsubscribeSelectedItem();
        }

        private void OnPickerDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            ClosePopupAndClearSearch();
        }

        private void HandleItemsSourceChanged(
            IEnumerable<CandidateOption>? oldItems,
            IEnumerable<CandidateOption>? newItems)
        {
            if (_subscribedCollection != null)
            {
                _subscribedCollection.CollectionChanged -= OnSourceCollectionChanged;
                _subscribedCollection = null;
            }

            if (newItems is INotifyCollectionChanged incc)
            {
                _subscribedCollection = incc;
                _subscribedCollection.CollectionChanged += OnSourceCollectionChanged;
            }

            ClosePopupAndClearSearch();
            RebuildFilteredCandidates();
        }

        private void OnSourceCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (DropPopup.IsOpen)
            {
                RebuildFilteredCandidates();
            }
        }

        private void HandleSelectedItemChanged(CandidateOption? oldItem, CandidateOption? newItem)
        {
            UnsubscribeSelectedItem();
            if (newItem != null)
            {
                _subscribedSelectedItem = newItem;
                _subscribedSelectedItem.PropertyChanged += OnSelectedOptionPropertyChanged;
            }

            UpdateSelectedDisplay();
        }

        private void UnsubscribeSelectedItem()
        {
            if (_subscribedSelectedItem != null)
            {
                _subscribedSelectedItem.PropertyChanged -= OnSelectedOptionPropertyChanged;
                _subscribedSelectedItem = null;
            }
        }

        private void OnSelectedOptionPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(CandidateOption.DisplayText) ||
                e.PropertyName == nameof(CandidateOption.DisabledReason) ||
                string.IsNullOrEmpty(e.PropertyName))
            {
                UpdateSelectedDisplay();
            }
        }

        private void UpdateSelectedDisplay()
        {
            if (_selectedDisplayBlock == null && RootButton.Template != null)
            {
                _selectedDisplayBlock = RootButton.Template.FindName("TxtSelectedDisplay", RootButton) as TextBlock;
            }

            CandidateOption? current = SelectedItem;
            string display = current?.DisplayText ?? "— Not selected —";

            if (_selectedDisplayBlock != null)
            {
                _selectedDisplayBlock.Text = display;
            }

            if (current == null)
            {
                RootButton.ToolTip = null;
            }
            else if (!string.IsNullOrWhiteSpace(current.DisabledReason))
            {
                RootButton.ToolTip = current.DisabledReason;
            }
            else
            {
                RootButton.ToolTip = current.DisplayText;
            }
        }

        private void RootButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (DropPopup.IsOpen)
            {
                DropPopup.IsOpen = false;
                RootButton.IsChecked = false;
                e.Handled = true;
            }
        }

        private void RootButton_Checked(object sender, RoutedEventArgs e)
        {
            if (!DropPopup.IsOpen)
            {
                DropPopup.IsOpen = true;
            }
        }

        private void RootButton_Unchecked(object sender, RoutedEventArgs e)
        {
            if (DropPopup.IsOpen)
            {
                DropPopup.IsOpen = false;
            }
        }

        private void DropPopup_Opened(object? sender, EventArgs e)
        {
            _isSuppressingSearchChange = true;
            try
            {
                TxtCandidateSearch.Text = string.Empty;
                UpdateSearchChromeVisibility();
            }
            finally
            {
                _isSuppressingSearchChange = false;
            }

            RebuildFilteredCandidates();

            if (SelectedItem != null && _filteredCandidates.Contains(SelectedItem))
            {
                LstCandidates.SelectedItem = SelectedItem;
                LstCandidates.ScrollIntoView(SelectedItem);
            }
            else
            {
                LstCandidates.SelectedIndex = -1;
            }

            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (DropPopup.IsOpen)
                {
                    TxtCandidateSearch.Focus();
                    TxtCandidateSearch.SelectAll();
                }
            }), DispatcherPriority.Input);
        }

        private void DropPopup_Closed(object? sender, EventArgs e)
        {
            RootButton.IsChecked = false;
            _isSuppressingSearchChange = true;
            try
            {
                TxtCandidateSearch.Text = string.Empty;
                UpdateSearchChromeVisibility();
            }
            finally
            {
                _isSuppressingSearchChange = false;
            }
        }

        private void ClosePopupAndClearSearch()
        {
            if (DropPopup.IsOpen)
            {
                DropPopup.IsOpen = false;
            }
            RootButton.IsChecked = false;
            _isSuppressingSearchChange = true;
            try
            {
                TxtCandidateSearch.Text = string.Empty;
                UpdateSearchChromeVisibility();
            }
            finally
            {
                _isSuppressingSearchChange = false;
            }
        }

        private void TxtCandidateSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateSearchChromeVisibility();
            if (_isSuppressingSearchChange)
            {
                return;
            }

            RebuildFilteredCandidates();

            if (_filteredCandidates.Count > 0)
            {
                CandidateOption? firstSelectable = FindFirstSelectable();
                if (firstSelectable != null)
                {
                    LstCandidates.SelectedItem = firstSelectable;
                    LstCandidates.ScrollIntoView(firstSelectable);
                }
                else
                {
                    LstCandidates.SelectedIndex = -1;
                }
            }
        }

        private void BtnClearCandidateSearch_Click(object sender, RoutedEventArgs e)
        {
            TxtCandidateSearch.Clear();
            TxtCandidateSearch.Focus();
        }

        private void TxtCandidateSearch_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Down)
            {
                MoveHighlight(+1);
                e.Handled = true;
            }
            else if (e.Key == Key.Up)
            {
                MoveHighlight(-1);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                CandidateOption? chosen = LstCandidates.SelectedItem as CandidateOption;
                if (chosen == null || !chosen.IsSelectable)
                {
                    chosen = FindFirstSelectable();
                }

                if (chosen != null && chosen.IsSelectable)
                {
                    CommitSelection(chosen);
                }
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                if (!string.IsNullOrEmpty(TxtCandidateSearch.Text))
                {
                    TxtCandidateSearch.Clear();
                }
                else
                {
                    DropPopup.IsOpen = false;
                }
                e.Handled = true;
            }
        }

        private void ListBoxItem_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is ListBoxItem item && item.DataContext is CandidateOption opt && opt.IsSelectable)
            {
                CommitSelection(opt);
                e.Handled = true;
            }
        }

        private void CommitSelection(CandidateOption option)
        {
            SelectedItem = option;
            DropPopup.IsOpen = false;
        }

        private void UpdateSearchChromeVisibility()
        {
            bool hasText = !string.IsNullOrEmpty(TxtCandidateSearch.Text);
            TxtCandidatePlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
            BtnClearCandidateSearch.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RebuildFilteredCandidates()
        {
            _filteredCandidates.Clear();

            IEnumerable<CandidateOption>? source = ItemsSource;
            if (source == null)
            {
                TxtEmptyMatches.Visibility = Visibility.Visible;
                return;
            }

            string query = (TxtCandidateSearch.Text ?? string.Empty).Trim();
            bool hasQuery = query.Length > 0;

            foreach (CandidateOption opt in source)
            {
                if (!hasQuery)
                {
                    _filteredCandidates.Add(opt);
                    continue;
                }

                if (opt.Parameter == null)
                {
                    continue;
                }

                bool matches = ParameterSearchMatcher.MatchesCandidate(
                    query,
                    opt.Parameter.Name,
                    opt.Parameter.Guid,
                    opt.Parameter.GroupName);

                if (!matches && opt.IsImportedErrorEntry && !string.IsNullOrEmpty(opt.DisplayText))
                {
                    matches = opt.DisplayText.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
                }

                if (matches)
                {
                    _filteredCandidates.Add(opt);
                }
            }

            TxtEmptyMatches.Visibility = _filteredCandidates.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private CandidateOption? FindFirstSelectable()
        {
            for (int i = 0; i < _filteredCandidates.Count; i++)
            {
                if (_filteredCandidates[i].IsSelectable)
                {
                    return _filteredCandidates[i];
                }
            }
            return null;
        }

        private void MoveHighlight(int delta)
        {
            if (_filteredCandidates.Count == 0)
            {
                return;
            }

            int currentIndex = LstCandidates.SelectedIndex;
            if (currentIndex < 0)
            {
                int start = delta > 0 ? 0 : _filteredCandidates.Count - 1;
                for (int idx = start; idx >= 0 && idx < _filteredCandidates.Count; idx += delta)
                {
                    if (_filteredCandidates[idx].IsSelectable)
                    {
                        LstCandidates.SelectedIndex = idx;
                        LstCandidates.ScrollIntoView(_filteredCandidates[idx]);
                        return;
                    }
                }
                return;
            }

            for (int idx = currentIndex + delta; idx >= 0 && idx < _filteredCandidates.Count; idx += delta)
            {
                if (_filteredCandidates[idx].IsSelectable)
                {
                    LstCandidates.SelectedIndex = idx;
                    LstCandidates.ScrollIntoView(_filteredCandidates[idx]);
                    return;
                }
            }
        }
    }
}
