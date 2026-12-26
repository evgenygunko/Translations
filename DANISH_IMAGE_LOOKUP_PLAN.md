# Images for Danish word meanings

CopyWords should show an image only when it clearly illustrates the Danish
definition beside it. For _skat_, search for both **treasure** and **tax**.
If only the collection of valuables has a matching picture, return that
picture for _treasure_ and leave the image for _tax_ empty.

## Current behavior

The [translation service](source/TranslatorApp/Services/TranslationsService.cs)
starts image lookup alongside translation for Danish words when the LaunchDarkly
flag `enable-danish-image-phrases` is on. The flag defaults to off. Once the
text is ready, the API waits one second for images.

The [phrase service](source/TranslatorApp/Services/ImagePhraseService.cs)
already batches meanings but can skip abstract ones. The
[matcher](source/TranslatorApp/Services/DanishImageMatcher.cs) asks an LLM to
inspect Wikimedia thumbnails. Late results and skipped meanings can both leave
images empty. Wikimedia request rejection remains unconfirmed.

## Implementation and verification

1. **Clean up the existing Danish image lookup.** Remove Wikimedia search
   and the LLM calls that generate search phrases and judge thumbnails.
   Remove obsolete prompts, models, service registrations and tests.
   Preserve shared LLM infrastructure, text translation, the feature flag
   and the per-meaning `ImageUrl` field. Run backend tests before adding
   SpanishDict.

2. **Test locally with saved articles.** Start with English entries for
   _treasure_ and _tax_. Check that each image belongs to the correct sense.
   Skip the deployment access check. SpanishDict availability and response
   times from the API host remain unverified.

3. **Adapt the SpanishDict parser in Translations.** Use the existing
   `CopyWordsDA/source/Parsers/SpanishDictPageParser.cs` and its tests as
   references. Preserve image URL encoding. Collect illustrated translations
   across entries and parts of speech, including their context and examples.
   Test multiple senses, missing images and encoded image paths.

4. **Generate one English term per meaning.** Run image lookup alongside
   the main translation. Send all Danish meanings in one LLM call with stable
   IDs, the headword, part of speech and definitions. Include abstract meanings.
   For the _skat_ definition describing a collection of valuables, expect
   _treasure_.

5. **Fetch each distinct English article once.** Use SpanishDict as the only
   image source. Request the URL-encoded term with `?langFrom=en`, for example
   [treasure](https://www.spanishdict.com/translate/treasure?langFrom=en).
   Cache parsed articles in memory by normalized English term. Share concurrent
   requests for the same term and allow retries after failures.

6. **Match illustrated senses in one more LLM call.** Supply the original
   Danish meanings and the illustrated candidates from their articles. Ask
   for a candidate ID or no match per meaning. Resolve IDs against the parsed
   candidates for that meaning. Leave ambiguous or invalid matches empty.

7. **Return a single response.** Run search-term generation and article lookup
   alongside translation. Once the text is ready, allow up to four more seconds
   for those lookups. Match the available candidates in one call with its own
   four-second timeout. The total additional wait is at most eight seconds. Return the translation and all completed matches through the existing
   per-meaning `ImageUrl` field. A failed or slow lookup must still allow the
   text and other successful matches through. The existing CopyWordsDA client
   already reads this field.

## Tests and rollout

- Run `dotnet test` from the Translations root. Cover distinct _skat_ meanings,
  repeated terms, cache reuse, ambiguous candidates, failed requests and the
  four-second budgets for search and matching.
- Check locally that CopyWordsDA displays the right image beside each meaning
  and handles an empty URL. Verify that disabling the flag skips image lookup
  and that other languages retain their existing behavior.
- Enable and verify `enable-danish-image-phrases` at rollout. Turn it off
  if image lookup causes problems.
