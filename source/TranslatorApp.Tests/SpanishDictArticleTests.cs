using System.Text.Json;
using FluentAssertions;

namespace TranslatorApp.Tests;

[TestClass]
public class SpanishDictArticleTests
{
    #region Public Methods

    [TestMethod]
    public void Treasure_OnlyTheHoardOfWealthHasAnImage()
    {
        var translations = ReadTranslations("treasure");

        translations.Should().HaveCount(5);
        translations.Where(t => t.ImagePath != null).Should().Equal(
            new Translation("noun", "hoard of wealth", "tesoro", "/dictionary-images/original/treasure.jpg"));
    }

    [TestMethod]
    public void Tax_TheFinancialNounAndVerbHaveSeparateImages()
    {
        var translations = ReadTranslations("tax");

        translations.Should().HaveCount(9);
        translations.Where(t => t.ImagePath != null).Should().Equal(
            new Translation("noun", "finance", "impuesto", "/dictionary-images/original/b1f79507-12bd-403c-9793-f8749abcf69a.jpg"),
            new Translation("transitive verb", "finance", "gravar", "/dictionary-images/original/022664fb-8a15-400a-a66b-24a5edd4664b.jpg"));
    }

    #endregion

    private static List<Translation> ReadTranslations(string word)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "TestData", "SpanishDict", word + ".json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var article = document.RootElement.GetProperty("sdDictionaryResultsProps");
        article.GetProperty("entryLang").GetString().Should().Be("en");

        var translations = new List<Translation>();
        foreach (var entry in article.GetProperty("entry").GetProperty("neodict").EnumerateArray())
        {
            entry.GetProperty("subheadword").GetString().Should().Be(word);
            foreach (var group in entry.GetProperty("posGroups").EnumerateArray())
            {
                string? partOfSpeech = group.GetProperty("pos").GetProperty("nameEn").GetString();
                foreach (var sense in group.GetProperty("senses").EnumerateArray())
                {
                    foreach (var translation in sense.GetProperty("translations").EnumerateArray())
                    {
                        translations.Add(new Translation(
                            partOfSpeech,
                            sense.GetProperty("context").GetString(),
                            translation.GetProperty("translation").GetString(),
                            translation.TryGetProperty("imagePath", out var image) ? image.GetString() : null));
                    }
                }
            }
        }

        return translations;
    }

    private sealed record Translation(string? PartOfSpeech, string? Context, string? Spanish, string? ImagePath);
}
