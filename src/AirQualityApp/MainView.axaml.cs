using System;
using AirQualityApp.Services;
using AirQualityApp.ViewModels;
using Avalonia;
using Avalonia.Controls;

namespace AirQualityApp
{
    public partial class MainView : UserControl
    {
        private readonly MainViewModel? viewModel;

        public MainView()
        {
            InitializeComponent();
            if (Design.IsDesignMode)
                return;

            IAirSource source = (Options.Simulate ? null : HardwareAirSource.TryOpen()) ?? (IAirSource)new SimulatedAirSource();
            viewModel = new MainViewModel(new AirMonitor(source));
            DataContext = viewModel;
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            viewModel?.Dispose(); // stops the sampling thread and puts the sensor to sleep
        }
    }
}
