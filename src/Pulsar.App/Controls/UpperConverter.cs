using System.Globalization;
using System.Windows.Data;

namespace Pulsar.App.Controls;

/// <summary>Títulos de painel em caixa alta, na fonte larga do tema.</summary>
public sealed class UpperConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value?.ToString()?.ToUpper(new CultureInfo("pt-BR"));

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
