using FluentAssertions;
using TranslatorApp.Services;

namespace TranslatorApp.Tests;

[TestClass]
public class SpanishDictPageParserTests
{
    private const string ImageBaseUrl = "https://sd-hegemone-production.sdcdns.com/dictionary-images/300/";

    #region Tests for Parse

    [TestMethod]
    public void Parse_Treasure_OnlyTheHoardOfWealthHasAnImage()
    {
        var translations = SpanishDictPageParser.Parse(ReadPage("treasure"));

        var treasure = translations.Should().ContainSingle().Which;
        treasure.Headword.Should().Be("treasure");
        treasure.PartOfSpeech.Should().Be("noun");
        treasure.SenseContext.Should().Be("hoard of wealth");
        treasure.Spanish.Should().Be("tesoro");
        treasure.ImageUrl.Should().Be(ImageBaseUrl + "treasure.jpg");
        treasure.Examples.Should().ContainSingle().Which.Should().Be(new SpanishDictExample(
            "The treasure chest contained coins and pearl necklaces.",
            "El cofre del tesoro contenía monedas y collares de perlas."));
    }

    [TestMethod]
    public void Parse_Tax_TheFinancialNounAndVerbHaveSeparateImages()
    {
        var translations = SpanishDictPageParser.Parse(ReadPage("tax"));

        translations.Should().HaveCount(2);
        var noun = translations.Single(t => t.PartOfSpeech == "noun");
        noun.SenseContext.Should().Be("finance");
        noun.Spanish.Should().Be("impuesto");
        noun.ImageUrl.Should().Be(ImageBaseUrl + "b1f79507-12bd-403c-9793-f8749abcf69a.jpg");
        noun.Examples.Single().TextEn.Should().Be("There is a 50% tax on imported footwear.");

        var verb = translations.Single(t => t.PartOfSpeech == "transitive verb");
        verb.SenseContext.Should().Be("finance");
        verb.Spanish.Should().Be("gravar");
        verb.ImageUrl.Should().Be(ImageBaseUrl + "022664fb-8a15-400a-a66b-24a5edd4664b.jpg");
        verb.Examples.Single().TextEn.Should().Be("Under the regulations of the tax reform, food and medicines are taxed at five percent.");
    }

    [TestMethod]
    public void Parse_NoDictionaryArticle_ReturnsNoImages()
    {
        SpanishDictPageParser.Parse("<html></html>").Should().BeEmpty();
        SpanishDictPageParser.Parse("<script>window.SD_COMPONENT_DATA = {};</script>").Should().BeEmpty();
    }

    #endregion

    #region Tests for ParseArticle

    [TestMethod]
    [DataRow("native%2C%20indigenous.jpg", "native%252C%2520indigenous.jpg")]
    [DataRow("temple; church.jpg", "temple%253B%2520church.jpg")]
    [DataRow("Glass+(empty).jpg", "Glass%2520%2528empty%2529.jpg")]
    [DataRow("don't worry.jpg", "don%2527t%2520worry.jpg")]
    public void ParseArticle_LaterEntry_EncodesOnlyTheIllustratedTranslation(string fileName, string expected)
    {
        string json = $$"""
            {
              "sdDictionaryResultsProps": {
                "entryLang": "en",
                "entry": {
                  "neodict": [
                    { "subheadword": "first", "posGroups": [] },
                    {
                      "subheadword": "second",
                      "posGroups": [
                        {
                          "pos": { "nameEn": "noun" },
                          "senses": [
                            {
                              "context": "object",
                              "translations": [
                                { "translation": "unillustrated", "imagePath": null },
                                { "translation": "blank", "imagePath": " " },
                                { "translation": "illustrated", "contextEn": "specific", "imagePath": "/original/{{fileName}}" }
                              ]
                            }
                          ]
                        }
                      ]
                    }
                  ]
                }
              }
            }
            """;

        var result = SpanishDictPageParser.ParseArticle(json).Should().ContainSingle().Which;

        result.Headword.Should().Be("second");
        result.SenseContext.Should().Be("object");
        result.Spanish.Should().Be("illustrated");
        result.TranslationContext.Should().Be("specific");
        result.Examples.Should().BeEmpty();
        result.ImageUrl.Should().Be(ImageBaseUrl + expected);
    }

    #endregion

    private static string ReadPage(string word)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "TestData", "SpanishDict", word + ".json");
        return $"<script>window.other = 1;</script><script>\n  window.SD_COMPONENT_DATA = {File.ReadAllText(path)};\n</script>";
    }
}
