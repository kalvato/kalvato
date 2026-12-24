using Kalvato.Languages;

namespace Kalvato.Core.Tests;

public class LanguageTests
{
    [Fact]
    public void The_languages_of_Kalvato_are_complete()
    {
        var panel = new PanelBuilder("test").AddLanguages();

        Assert.Equal(["en", "es", "de", "fr", "pt", "ar", "fa"], panel.Languages.Select(language => language.Code));
        var texts = panel.Languages[1].Words.Keys.ToHashSet();
        Assert.True(texts.Count > 500);
        Assert.All(panel.Languages.Skip(1), language => Assert.True(texts.SetEquals(language.Words.Keys), language.Code));
        Assert.Equal(["ar", "fa"], panel.Languages.Where(language => language.IsRightToLeft).Select(language => language.Code));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Words_of_the_app_win_over_the_words_of_Kalvato(bool isFirst)
    {
        var panel = new PanelBuilder("test");
        var own = new Dictionary<string, string> { ["Save"] = "Grabar", ["Shelf"] = "Estante" };
        _ = isFirst ? panel.AddLanguage("es", "Castellano", own).AddLanguages("ES") : panel.AddLanguages("ES").AddLanguage("es", "Castellano", own);

        var spanish = Assert.Single(panel.Languages, language => language.Code == "es");
        Assert.Equal("Castellano", spanish.Name);
        Assert.Equal("Grabar", spanish.Words["Save"]);
        Assert.Equal("Estante", spanish.Words["Shelf"]);
        Assert.Equal("Cancelar", spanish.Words["Cancel"]);
    }

    [Fact]
    public void An_unknown_language_says_what_there_is()
    {
        var error = Assert.Throws<KalvatoConfigurationException>(() => new PanelBuilder("test").AddLanguages("it"));

        Assert.Contains("es, de, fr, pt, ar, fa", error.Message, StringComparison.Ordinal);
    }
}
