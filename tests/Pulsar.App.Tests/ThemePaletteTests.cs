using System.Windows.Media;
using Pulsar.App.Themes;
using Xunit;

namespace Pulsar.App.Tests;

/// <summary>Os quatro temas: todas as cores existem e o texto continua legível em cada um.</summary>
public class ThemePaletteTests
{
    [Theory]
    [InlineData("sodio")]
    [InlineData("neon")]
    [InlineData("cometa")]
    [InlineData("claro")]
    public void Todo_tema_mantem_texto_legivel(string id)
    {
        var palette = ThemePalette.Current;
        palette.Apply(id);

        foreach (string key in ThemePalette.Keys) Assert.Equal(255, palette[key].A);

        foreach (string surface in new[] { "Bg0", "Bg1", "Bg2" })
        {
            Assert.True(Contrast(palette["Text"], palette[surface]) >= 7, $"Text/{surface}");
            foreach (string ink in new[] { "TextDim", "Accent", "Warn", "Danger" })
                Assert.True(Contrast(palette[ink], palette[surface]) >= 4.5, $"{ink}/{surface}");
        }

        Assert.True(Contrast(palette["OnAccent"], palette["Accent"]) >= 4.5, "botão primário");
        Assert.True(Contrast(palette["OnAccent"], palette["Danger"]) >= 4.5, "Parar");
    }

    [Theory]
    [InlineData("NEON", "neon")]
    [InlineData(" claro\n", "claro")]
    [InlineData("roxo", "sodio")]
    [InlineData(null, "sodio")]
    public void Preferencia_salva_invalida_cai_no_padrao(string? saved, string expected) =>
        Assert.Equal(expected, ThemePalette.Normalize(saved));

    [Fact]
    public void O_botao_de_tema_percorre_os_quatro_e_volta()
    {
        string id = ThemePalette.DefaultId;
        foreach (var _ in ThemePalette.Themes) id = ThemePalette.Next(id);

        Assert.Equal(ThemePalette.DefaultId, id);
    }

    private static double Contrast(Color a, Color b)
    {
        static double Channel(byte c)
        {
            double v = c / 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        static double Luminance(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);

        double high = Math.Max(Luminance(a), Luminance(b)), low = Math.Min(Luminance(a), Luminance(b));
        return (high + 0.05) / (low + 0.05);
    }
}
