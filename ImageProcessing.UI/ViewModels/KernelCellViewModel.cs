using CommunityToolkit.Mvvm.ComponentModel;

namespace ImageProcessing.UI.ViewModels;

/// <summary>
/// Комірка користувацької матриці згортки (3x3 або 5x5) для двосторонньої прив'язки в UI.
/// </summary>
public partial class KernelCellViewModel : ObservableObject
{
    [ObservableProperty]
    private string _valueText = "0";

    public KernelCellViewModel(float initialValue = 0f)
    {
        _valueText = initialValue.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
    }
}
