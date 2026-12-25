using System.Text.RegularExpressions;
using Kalvato.Languages;

namespace Kalvato.Core.Tests;

public class LanguageTests
{
    [Fact]
    public void The_languages_of_Kalvato_are_complete()
    {
        var panel = new PanelBuilder("test").AddLanguages();

        Assert.Equal(["en", "es", "de", "fr", "pt", "ar", "fa", "nl", "pl", "lt", "uk", "ru", "tr", "hi", "ja", "zh"], panel.Languages.Select(language => language.Code));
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Words_of_a_plugin_fill_gaps_in_languages_of_the_app(bool isFirst)
    {
        var panel = new PanelBuilder("test");
        void App() => panel.AddLanguages("es").AddLanguage("pt-BR", "Português", new Dictionary<string, string> { ["Shelf"] = "Prateleira" });
        void Plugin() => panel.AddPlugin(new Shelves());
        foreach (var step in isFirst ? new[] { Plugin, App } : [App, Plugin])
        {
            step();
            Assert.DoesNotContain(panel.Languages, language => language.Code is "de" or "pt");
        }

        Assert.Equal(["en", "es", "pt-BR"], panel.Languages.Select(language => language.Code));
        Assert.Equal(("Guardar", "Estante"), (panel.Languages[1].Words["Save"], panel.Languages[1].Words["Shelf"]));
        Assert.Equal(("Prateleira", "Caixa"), (panel.Languages[2].Words["Shelf"], panel.Languages[2].Words["Box"]));
    }

    private sealed class Shelves : IKalvatoPlugin
    {
        public void Configure(PanelBuilder panel) => panel
            .AddWords("es", new Dictionary<string, string> { ["Save"] = "Grabar", ["Shelf"] = "Estante" })
            .AddWords("de", new Dictionary<string, string> { ["Shelf"] = "Regal" })
            .AddWords("pt", new Dictionary<string, string> { ["Shelf"] = "Estante", ["Box"] = "Caixa" });
    }

    [Fact]
    public void Words_can_come_from_an_embedded_file()
    {
        var kalvato = typeof(PanelBuilder).Assembly;
        var panel = new PanelBuilder("test").AddLanguage("es", "Español", new Dictionary<string, string>()).AddWords("es", kalvato, "languages/es.json");

        Assert.Equal("Cancelar", panel.Languages[1].Words["Cancel"]);
        Assert.Contains("missing.json", Assert.Throws<KalvatoConfigurationException>(() => panel.AddWords("es", kalvato, "missing.json")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_translation_keeps_the_places_for_values()
    {
        static IEnumerable<string> Places(string text) => Regex.Matches(text, @"\{\w+\}").Select(match => match.Value).Distinct().Order();

        foreach (var language in new PanelBuilder("test").AddLanguages().Languages.Skip(1))
        {
            Assert.All(language.Words, word => Assert.True(Places(word.Key).SequenceEqual(Places(word.Value)), $"{language.Code}: {word.Key}"));
        }
    }

    [Theory]
    [InlineData("tr", "İSTANBUL ILIK", "istanbul ılık")]
    [InlineData("ru", "Заказ", "заказ")]
    [InlineData("de", "Bestellung", "Bestellung")]
    public void A_label_inside_a_sentence_follows_the_language(string code, string label, string expected)
    {
        var before = Text.Language;
        try
        {
            Text.Language = new PanelBuilder("test").AddLanguages(code).Languages.Single(language => language.Code == code);
            Assert.Equal(expected, Text.Inside(label));
        }
        finally
        {
            Text.Language = before;
        }
    }

    [Fact]
    public void An_unknown_language_says_what_there_is()
    {
        var error = Assert.Throws<KalvatoConfigurationException>(() => new PanelBuilder("test").AddLanguages("it"));

        Assert.Contains("es, de, fr, pt, ar, fa, nl, pl, lt, uk, ru, tr, hi, ja, zh", error.Message, StringComparison.Ordinal);
    }
}
