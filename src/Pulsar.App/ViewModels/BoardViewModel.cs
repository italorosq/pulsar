using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pulsar.Core.Geometry;
using Pulsar.Core.Jobs;

namespace Pulsar.App.ViewModels;

public partial class BoardViewModel : ObservableObject
{
    [ObservableProperty] private BoardSide side = BoardSide.Top;
    [ObservableProperty] private double boardWidth = 100;
    [ObservableProperty] private bool boardFlipped;
    [ObservableProperty] private double alignmentTolerance = 0.1;
    [ObservableProperty] private string expected1X = "10";
    [ObservableProperty] private string expected1Y = "10";
    [ObservableProperty] private string expected2X = "90";
    [ObservableProperty] private string expected2Y = "10";
    [ObservableProperty] private string measured1X = "10";
    [ObservableProperty] private string measured1Y = "10";
    [ObservableProperty] private string measured2X = "90";
    [ObservableProperty] private string measured2Y = "10";
    [ObservableProperty] private string status = "Selecione a face e meça os dois fiduciais.";
    [ObservableProperty] private FiducialAlignment? alignment;

    public IReadOnlyList<BoardSide> Sides { get; } = Enum.GetValues<BoardSide>();

    public bool IsAlignmentValid => Alignment is { } value && value.IsWithin(AlignmentTolerance);
    public bool CanPrepareBottom => Side == BoardSide.Top || BoardFlipped;

    partial void OnSideChanged(BoardSide value)
    {
        if (value == BoardSide.Top) BoardFlipped = false;
        Status = value == BoardSide.Bottom
            ? "Vire a placa, confirme a operação e meça os dois fiduciais da face inferior."
            : "Face superior selecionada. Meça os dois fiduciais.";
        OnPropertyChanged(nameof(CanPrepareBottom));
    }

    partial void OnBoardFlippedChanged(bool value)
    {
        OnPropertyChanged(nameof(CanPrepareBottom));
        if (Side == BoardSide.Bottom && !value)
        {
            Alignment = null;
            Status = "A face inferior exige confirmação de que a placa foi virada.";
        }
    }

    partial void OnAlignmentChanged(FiducialAlignment? value)
    {
        OnPropertyChanged(nameof(IsAlignmentValid));
    }

    partial void OnAlignmentToleranceChanged(double value)
    {
        OnPropertyChanged(nameof(IsAlignmentValid));
    }

    [RelayCommand]
    private void ConfirmFlip()
    {
        if (Side != BoardSide.Bottom)
        {
            Status = "Selecione Face inferior antes de confirmar a virada.";
            return;
        }

        BoardFlipped = true;
        Status = "Placa virada confirmada. Meça os fiduciais da face inferior.";
    }

    [RelayCommand]
    private void MeasureAlignment()
    {
        if (Side == BoardSide.Bottom && !BoardFlipped)
        {
            Status = "Confirme a virada da placa antes de medir a face inferior.";
            return;
        }

        if (!TryRead(out var expectedFirst, Expected1X, Expected1Y)
            || !TryRead(out var expectedSecond, Expected2X, Expected2Y)
            || !TryRead(out var measuredFirst, Measured1X, Measured1Y)
            || !TryRead(out var measuredSecond, Measured2X, Measured2Y)
            || !double.TryParse(BoardWidth.ToString(CultureInfo.InvariantCulture), NumberStyles.Float,
                CultureInfo.InvariantCulture, out double width)
            || width <= 0)
        {
            Alignment = null;
            Status = "Informe coordenadas numéricas válidas para os dois fiduciais.";
            return;
        }

        try
        {
            Alignment = BoardTransform.Fit(
                expectedFirst,
                expectedSecond,
                measuredFirst,
                measuredSecond,
                Side == BoardSide.Bottom,
                width);

            Status = IsAlignmentValid
                ? $"Alinhamento aprovado: erro máximo {Alignment.Value.MaximumErrorMm:0.###} mm."
                : $"Alinhamento recusado: erro máximo {Alignment.Value.MaximumErrorMm:0.###} mm.";
        }
        catch (ArgumentException ex)
        {
            Alignment = null;
            Status = ex.Message;
        }
    }

    private static bool TryRead(out PointMm point, string x, string y)
    {
        double px = 0;
        double py = 0;
        bool valid = double.TryParse(x, NumberStyles.Float, CultureInfo.CurrentCulture, out px)
            && double.TryParse(y, NumberStyles.Float, CultureInfo.CurrentCulture, out py)
            && double.IsFinite(px)
            && double.IsFinite(py);
        point = new PointMm(px, py);
        return valid;
    }
}
