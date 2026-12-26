using TranslatorApp.Models;

namespace TranslatorApp.Services
{
    public interface ISoundFileDownloader
    {
        Task<byte[]> DownloadSoundFileAsync(string url, CancellationToken cancellationToken);
    }

    public class SoundFileDownloader : ISoundFileDownloader
    {
        private const string BrowserAcceptLanguageHeader = "en,ru;q=0.9,da;q=0.8,es;q=0.7";

        private readonly HttpClient _httpClient;

        public SoundFileDownloader(HttpClient httpClient)
        {
            _httpClient = httpClient;
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(BrowserHeaders.UserAgent);
            _httpClient.DefaultRequestHeaders.AcceptLanguage.ParseAdd(BrowserAcceptLanguageHeader);
        }

        public async Task<byte[]> DownloadSoundFileAsync(string url, CancellationToken cancellationToken)
        {
            using HttpResponseMessage response = await _httpClient.GetAsync(url, cancellationToken);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsByteArrayAsync(cancellationToken);
        }
    }
}
