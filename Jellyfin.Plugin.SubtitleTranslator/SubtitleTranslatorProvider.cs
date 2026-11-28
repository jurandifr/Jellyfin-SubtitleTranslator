using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Providers;

namespace Jellyfin.Plugin.SubtitleTranslator;

/// <summary>
/// Offers translated versions of local SRT files and text-based embedded subtitles.
/// </summary>
public sealed class SubtitleTranslatorProvider : ISubtitleProvider
{
    private const int MaxSubtitleBytes = 5 * 1024 * 1024;
    private const int CuesPerRequest = 12;
    private static readonly HttpClient HttpClient = new();
    private static readonly byte[] SubtitleIdKey = RandomNumberGenerator.GetBytes(32);
    private static readonly Regex TimingLine = new(
        @"^\d{2}:\d{2}:\d{2}[,.]\d{3}\s+-->\s+\d{2}:\d{2}:\d{2}[,.]\d{3}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> TextSubtitleCodecs = new(StringComparer.OrdinalIgnoreCase)
    {
        "ass", "ssa", "subrip", "text", "webvtt", "mov_text", "microdvd", "sami", "realtext"
    };
    private readonly IMediaEncoder _mediaEncoder;

    /// <summary>
    /// Initializes a new instance of the <see cref="SubtitleTranslatorProvider"/> class.
    /// </summary>
    public SubtitleTranslatorProvider(IMediaEncoder mediaEncoder)
    {
        _mediaEncoder = mediaEncoder;
    }

    /// <inheritdoc />
    public string Name => Plugin.Instance?.Name ?? "Tradutor de legendas";

    /// <inheritdoc />
    public IEnumerable<VideoContentType> SupportedMediaTypes =>
        [VideoContentType.Episode, VideoContentType.Movie];

    /// <inheritdoc />
    public async Task<IEnumerable<RemoteSubtitleInfo>> Search(
        SubtitleSearchRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(request.MediaPath) || !File.Exists(request.MediaPath))
        {
            return [];
        }

        var configuredLanguage = NormalizeLanguage(
            Plugin.Instance?.Configuration.DefaultTargetLanguage ?? "pt-BR");
        var requestedLanguage = !string.IsNullOrWhiteSpace(request.Language)
            ? request.Language
            : request.TwoLetterISOLanguageName;
        var targetLanguage = string.IsNullOrWhiteSpace(requestedLanguage)
            ? configuredLanguage
            : NormalizeLanguage(requestedLanguage);
        if (!targetLanguage.Contains('-')
            && configuredLanguage.StartsWith(targetLanguage + "-", StringComparison.OrdinalIgnoreCase))
        {
            targetLanguage = configuredLanguage;
        }
        var candidates = new List<SubtitleSource>();
        var directory = Path.GetDirectoryName(request.MediaPath);
        var videoName = Path.GetFileNameWithoutExtension(request.MediaPath);
        if (directory is not null && Directory.Exists(directory))
        {
            candidates.AddRange(Directory.EnumerateFiles(directory)
                .Where(path => IsSidecarForVideo(path, videoName))
                .Select(path => new SubtitleSource(path, null, Path.GetFileName(path), null)));
        }

        candidates.AddRange(await FindEmbeddedSubtitlesAsync(request.MediaPath, cancellationToken).ConfigureAwait(false));
        return candidates.Select(source => new RemoteSubtitleInfo
        {
            Id = EncodeSubtitleId(new SubtitleId(source.Path, targetLanguage, source.StreamIndex)),
            ProviderName = Name,
            Name = $"Traduzir para {targetLanguage} — {source.Name}",
            Format = "srt",
            ThreeLetterISOLanguageName = CultureInfo.GetCultureInfo(targetLanguage).ThreeLetterISOLanguageName,
            Author = source.Language,
            Comment = source.StreamIndex.HasValue ? "Legenda embutida" : "Arquivo externo",
            MachineTranslated = true
        }).ToArray();
    }

    /// <inheritdoc />
    public async Task<SubtitleResponse> GetSubtitles(string id, CancellationToken cancellationToken)
    {
        var subtitleId = DecodeSubtitleId(id);
        var originalText = subtitleId.StreamIndex.HasValue
            ? await ExtractEmbeddedSubtitleAsync(
                subtitleId.SourcePath,
                subtitleId.StreamIndex.Value,
                cancellationToken).ConfigureAwait(false)
            : await ReadSidecarSubtitleAsync(subtitleId.SourcePath, cancellationToken).ConfigureAwait(false);
        var translatedText = await TranslateSrtAsync(
            originalText,
            subtitleId.TargetLanguage,
            cancellationToken).ConfigureAwait(false);

        return new SubtitleResponse
        {
            Language = subtitleId.TargetLanguage,
            Format = "srt",
            IsForced = false,
            IsHearingImpaired = false,
            Stream = new MemoryStream(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(translatedText))
        };
    }

    private async Task<IEnumerable<SubtitleSource>> FindEmbeddedSubtitlesAsync(
        string mediaPath,
        CancellationToken cancellationToken)
    {
        var result = await RunProcessAsync(
            _mediaEncoder.ProbePath,
            ["-v", "error", "-select_streams", "s", "-show_entries", "stream=index,codec_name:stream_tags=language,title", "-of", "json", mediaPath],
            cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(result);
        if (!document.RootElement.TryGetProperty("streams", out var streams)
            || streams.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("FFprobe retornou uma lista de faixas inválida.");
        }

        var sources = new List<SubtitleSource>();
        foreach (var stream in streams.EnumerateArray())
        {
            var codec = stream.TryGetProperty("codec_name", out var codecProperty)
                ? codecProperty.GetString()
                : null;
            if (codec is null || !TextSubtitleCodecs.Contains(codec)
                || !stream.TryGetProperty("index", out var indexProperty)
                || !indexProperty.TryGetInt32(out var streamIndex))
            {
                continue;
            }

            var tags = stream.TryGetProperty("tags", out var streamTags) ? streamTags : default;
            var language = tags.ValueKind == JsonValueKind.Object
                && tags.TryGetProperty("language", out var languageProperty)
                ? languageProperty.GetString()
                : null;
            var title = tags.ValueKind == JsonValueKind.Object
                && tags.TryGetProperty("title", out var titleProperty)
                ? titleProperty.GetString()
                : null;
            var description = string.Join(" · ", new[] { title, language, codec }.Where(value => !string.IsNullOrWhiteSpace(value)));
            sources.Add(new SubtitleSource(mediaPath, streamIndex, description, language));
        }

        return sources;
    }

    private async Task<string> ExtractEmbeddedSubtitleAsync(
        string mediaPath,
        int streamIndex,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(mediaPath))
        {
            throw new FileNotFoundException("O arquivo de vídeo da legenda embutida não foi encontrado.", mediaPath);
        }

        var output = await RunProcessAsync(
            _mediaEncoder.EncoderPath,
            ["-nostdin", "-v", "error", "-i", mediaPath, "-map", $"0:{streamIndex}", "-f", "srt", "pipe:1"],
            cancellationToken).ConfigureAwait(false);
        if (Encoding.UTF8.GetByteCount(output) > MaxSubtitleBytes)
        {
            throw new InvalidDataException($"A legenda excede o limite de {MaxSubtitleBytes} bytes.");
        }

        if (!output.Split(["\r\n", "\n"], StringSplitOptions.None).Any(TimingLine.IsMatch))
        {
            throw new InvalidDataException("FFmpeg não conseguiu extrair uma legenda SRT de texto desta faixa.");
        }

        return output;
    }

    private static async Task<string> ReadSidecarSubtitleAsync(
        string sourcePath,
        CancellationToken cancellationToken)
    {
        if (!Path.GetExtension(sourcePath).Equals(".srt", StringComparison.OrdinalIgnoreCase)
            || !File.Exists(sourcePath))
        {
            throw new FileNotFoundException("A legenda SRT de origem não foi encontrada.", sourcePath);
        }

        if (new FileInfo(sourcePath).Length > MaxSubtitleBytes)
        {
            throw new InvalidDataException($"A legenda excede o limite de {MaxSubtitleBytes} bytes.");
        }

        return await File.ReadAllTextAsync(sourcePath, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> TranslateSrtAsync(
        string content,
        string targetLanguage,
        CancellationToken cancellationToken)
    {
        var newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var blocks = Regex.Split(content.TrimEnd('\r', '\n'), @"(?:\r?\n){2,}");
        var cues = new List<SubtitleCue>();
        foreach (var block in blocks)
        {
            var lines = block.Split(["\r\n", "\n"], StringSplitOptions.None);
            var timingIndex = Array.FindIndex(lines, line => TimingLine.IsMatch(line));
            if (timingIndex >= 0 && timingIndex < lines.Length - 1)
            {
                cues.Add(new SubtitleCue(lines, timingIndex));
            }
        }

        if (cues.Count == 0)
        {
            throw new InvalidDataException("A faixa selecionada não contém legendas SRT legíveis.");
        }

        var translations = new string[cues.Count];
        var texts = cues.Select(cue => string.Join("\n", cue.Lines.Skip(cue.TimingIndex + 1))).ToArray();
        for (var start = 0; start < texts.Length; start += CuesPerRequest)
        {
            var batch = texts.Skip(start).Take(CuesPerRequest).ToArray();
            var translatedBatch = await TranslateBatchAsync(batch, targetLanguage, cancellationToken).ConfigureAwait(false);
            if (translatedBatch.Length != batch.Length)
            {
                throw new InvalidDataException("O modelo retornou uma quantidade inesperada de trechos traduzidos.");
            }

            Array.Copy(translatedBatch, 0, translations, start, translatedBatch.Length);
        }

        for (var index = 0; index < cues.Count; index++)
        {
            cues[index].TranslatedText = translations[index];
        }

        var cueIndex = 0;
        var outputBlocks = new List<string>(blocks.Length);
        foreach (var block in blocks)
        {
            var lines = block.Split(["\r\n", "\n"], StringSplitOptions.None);
            var timingIndex = Array.FindIndex(lines, line => TimingLine.IsMatch(line));
            outputBlocks.Add(timingIndex >= 0 && timingIndex < lines.Length - 1
                ? string.Join("\n", cues[cueIndex].Lines
                    .Take(cues[cueIndex].TimingIndex + 1)
                    .Append(cues[cueIndex++].TranslatedText ?? string.Empty))
                : block);
        }

        return string.Join(newline + newline, outputBlocks) + (content.EndsWith('\n') ? newline : string.Empty);
    }

    private static async Task<string[]> TranslateBatchAsync(
        string[] texts,
        string targetLanguage,
        CancellationToken cancellationToken)
    {
        var configuration = Plugin.Instance?.Configuration
            ?? throw new InvalidOperationException("A configuração do plugin não está disponível.");
        var baseUri = GetBaseUri(configuration.LmStudioBaseUrl);
        var model = string.IsNullOrWhiteSpace(configuration.Model)
            ? await GetLoadedModelAsync(baseUri, configuration.ApiKey, cancellationToken).ConfigureAwait(false)
            : configuration.Model.Trim();
        var endpoint = new Uri(baseUri, "chat/completions");
        var payload = new
        {
            model,
            temperature = 0.1,
            stream = false,
            messages = new object[]
            {
                new
                {
                    role = "system",
                    content = $"Translate every subtitle text to language '{targetLanguage}'. Return only a valid JSON array of strings, with exactly one translation per input item and in the same order. Preserve meaning, line breaks, HTML tags, and formatting. Do not add commentary."
                },
                new
                {
                    role = "user",
                    content = JsonSerializer.Serialize(texts)
                }
            }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(payload)
        };
        AddApiKey(request, configuration.ApiKey);
        using var response = await HttpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(responseStream, cancellationToken: cancellationToken).ConfigureAwait(false);
        var content = document.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString();
        if (string.IsNullOrWhiteSpace(content))
        {
            throw new InvalidDataException("O LM Studio retornou uma resposta vazia.");
        }

        var json = RemoveMarkdownFence(content);
        var translations = JsonSerializer.Deserialize<string[]>(json);
        return translations ?? throw new InvalidDataException("O modelo não retornou um array JSON de traduções.");
    }

    private static async Task<string> GetLoadedModelAsync(
        Uri baseUri,
        string apiKey,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, "models"));
        AddApiKey(request, apiKey);
        using var response = await HttpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(responseStream, cancellationToken: cancellationToken).ConfigureAwait(false);
        var models = document.RootElement.GetProperty("data");
        var firstModel = models.ValueKind == JsonValueKind.Array
            ? models.EnumerateArray().FirstOrDefault()
            : default;
        var firstModelId = firstModel.ValueKind == JsonValueKind.Object
            && firstModel.TryGetProperty("id", out var idProperty)
            ? idProperty.GetString()
            : null;
        return !string.IsNullOrWhiteSpace(firstModelId)
            ? firstModelId
            : throw new InvalidOperationException("Nenhum modelo carregado foi encontrado no LM Studio.");
    }

    private static Uri GetBaseUri(string value)
    {
        if (!Uri.TryCreate(value.TrimEnd('/') + "/", UriKind.Absolute, out var baseUri)
            || (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("Configure uma URL HTTP ou HTTPS válida para a API do LM Studio.");
        }

        return baseUri;
    }

    private static void AddApiKey(HttpRequestMessage request, string apiKey)
    {
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);
        }
    }

    private static async Task<string> RunProcessAsync(
        string executable,
        IEnumerable<string> arguments,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
        {
            throw new FileNotFoundException("O executável FFmpeg/FFprobe configurado no Jellyfin não foi encontrado.", executable);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException($"Não foi possível iniciar o processo {Path.GetFileName(executable)}.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        using var registration = timeout.Token.Register(() =>
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }
        });

        var stdoutTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderrTask = process.StandardError.ReadToEndAsync(timeout.Token);
        await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"{Path.GetFileName(executable)} falhou com código {process.ExitCode}: {stderr.Trim()}");
        }

        return stdout;
    }

    private static bool IsSidecarForVideo(string path, string videoName)
    {
        if (!Path.GetExtension(path).Equals(".srt", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var subtitleName = Path.GetFileNameWithoutExtension(path);
        return subtitleName.Equals(videoName, StringComparison.OrdinalIgnoreCase)
            || subtitleName.StartsWith(videoName + ".", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeLanguage(string language)
    {
        var normalized = language.Trim().Replace('_', '-');
        try
        {
            return CultureInfo.GetCultureInfo(normalized).Name;
        }
        catch (CultureNotFoundException)
        {
            var culture = CultureInfo.GetCultures(CultureTypes.AllCultures)
                .FirstOrDefault(candidate =>
                    candidate.ThreeLetterISOLanguageName.Equals(normalized, StringComparison.OrdinalIgnoreCase));
            return culture?.Name
                ?? throw new CultureNotFoundException($"Código de idioma inválido: {language}");
        }
    }

    private static string EncodeSubtitleId(SubtitleId subtitleId)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(subtitleId);
        var signature = HMACSHA256.HashData(SubtitleIdKey, payload);
        var token = new byte[payload.Length + signature.Length];
        Buffer.BlockCopy(payload, 0, token, 0, payload.Length);
        Buffer.BlockCopy(signature, 0, token, payload.Length, signature.Length);
        return Convert.ToBase64String(token);
    }

    private static SubtitleId DecodeSubtitleId(string id)
    {
        try
        {
            var token = Convert.FromBase64String(id);
            if (token.Length <= 32)
            {
                throw new InvalidDataException("O identificador da legenda é inválido.");
            }

            var payloadLength = token.Length - 32;
            var payload = token.AsSpan(0, payloadLength);
            var signature = token.AsSpan(payloadLength);
            var expectedSignature = HMACSHA256.HashData(SubtitleIdKey, payload);
            if (!CryptographicOperations.FixedTimeEquals(signature, expectedSignature))
            {
                throw new InvalidDataException("O identificador da legenda é inválido ou expirou.");
            }

            var subtitleId = JsonSerializer.Deserialize<SubtitleId>(payload);
            if (subtitleId is null || string.IsNullOrWhiteSpace(subtitleId.SourcePath)
                || string.IsNullOrWhiteSpace(subtitleId.TargetLanguage))
            {
                throw new InvalidDataException("O identificador da legenda é inválido.");
            }

            return subtitleId with { TargetLanguage = NormalizeLanguage(subtitleId.TargetLanguage) };
        }
        catch (FormatException exception)
        {
            throw new InvalidDataException("O identificador da legenda é inválido.", exception);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("O identificador da legenda é inválido.", exception);
        }
    }

    private static string RemoveMarkdownFence(string content)
    {
        var trimmed = content.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return trimmed;
        }

        var firstNewline = trimmed.IndexOf('\n');
        var closingFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
        return firstNewline >= 0 && closingFence > firstNewline
            ? trimmed[(firstNewline + 1)..closingFence].Trim()
            : trimmed;
    }

    private sealed record SubtitleSource(string Path, int? StreamIndex, string Name, string? Language);

    private sealed record SubtitleId(string SourcePath, string TargetLanguage, int? StreamIndex);

    private sealed class SubtitleCue(string[] lines, int timingIndex)
    {
        public string[] Lines { get; } = lines;

        public int TimingIndex { get; } = timingIndex;

        public string? TranslatedText { get; set; }
    }
}
