using System;
using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Data;
using System.ComponentModel;
using SwiftGrab.Models;
using SwiftGrab.Helpers;
using SwiftGrab.Services;

namespace SwiftGrab.ViewModels
{
    /// <summary>
    /// Design-time only ViewModel for MainWindow.
    /// Provides mock properties and non-functional commands for XAML Designer preview.
    /// This prevents Designer errors when MainViewModel cannot be instantiated due to missing DI services.
    /// 
    /// Usage: Set d:DataContext="{x:Type local:DesignTimeMainViewModel}" in MainWindow.xaml root element.
    /// The Designer will use this VM for preview; runtime uses the real MainViewModel.
    /// </summary>
    public class DesignTimeMainViewModel : BaseViewModel
    {
        private string _title = "SwiftGrab – Download Manager";
        public string Title
        {
            get => _title;
            set => SetProperty(ref _title, value);
        }

        private string _status = "Ready · All systems operational";
        public string Status
        {
            get => _status;
            set => SetProperty(ref _status, value);
        }

        private double _progress = 45.5;
        public double Progress
        {
            get => _progress;
            set => SetProperty(ref _progress, value);
        }

        private DownloadItemViewModel? _selectedItem;
        public DownloadItemViewModel? SelectedItem
        {
            get => _selectedItem;
            set => SetProperty(ref _selectedItem, value);
        }

        public ObservableCollection<DownloadItemViewModel> Downloads { get; } = new();
        public ObservableCollection<DownloadSegment> Segments { get; } = new();

        /// <summary>
        /// Design-time notifications (empty collection, just for binding).
        /// </summary>
        public ObservableCollection<ToastNotification> Notifications { get; } = new();

        public ICollectionView DownloadsView { get; }

        // Design-time mock commands (do nothing)
        private RelayCommand? _noOpCommand;
        public ICommand AddDownloadCommand => _noOpCommand ??= new RelayCommand(_ => { });
        public ICommand StartDownloadCommand => _noOpCommand ??= new RelayCommand(_ => { });
        public ICommand PauseSelectedCommand => _noOpCommand ??= new RelayCommand(_ => { });
        public ICommand PauseAllCommand => _noOpCommand ??= new RelayCommand(_ => { });
        public ICommand DeleteSelectedCommand => _noOpCommand ??= new RelayCommand(_ => { });
        public ICommand ClearCompletedCommand => _noOpCommand ??= new RelayCommand(_ => { });
        public ICommand StartQueueCommand => _noOpCommand ??= new RelayCommand(_ => { });
        public ICommand StopQueueCommand => _noOpCommand ??= new RelayCommand(_ => { });
        public ICommand ShowCompletedCommand => _noOpCommand ??= new RelayCommand(_ => { });
        public ICommand ShowInProgressCommand => _noOpCommand ??= new RelayCommand(_ => { });
        public ICommand ShowAllCommand => _noOpCommand ??= new RelayCommand(_ => { });

        public DesignTimeMainViewModel()
        {
            // Create filtered view for design-time preview (empty, just for binding support)
            var collectionViewSource = new CollectionViewSource { Source = Downloads };
            DownloadsView = collectionViewSource.View;

            // No mock data needed - Designer just needs the collection binding structure.
            // This is intentionally minimal to avoid build errors from model-specific logic.
        }
    }
}

