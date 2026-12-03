using System.Globalization;
using System.IO;
using System.Net.WebSockets;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace SlideVoice.Services;

/// <summary>
/// Нейросетевые голоса Microsoft (те же, что в функции «Читать вслух» браузера Edge).
/// Звучат естественно, но требуют интернета. Возвращает MP3 (24 кГц, моно).
/// </summary>
public sealed class NeuralVoiceEngine
{
    private const string TrustedClientToken = "6A5AA1D4EAFF4E9FB37E23D68491D6F4";
    private const string ChromiumVersion = "130.0.2849.68";
    private const string Endpoint = "wss://speech.platform.bing.com/consumer/speech/synthesize/readaloud/edge/v1";
    private const string ConfigJson =
        "{\"context\":{\"synthesis\":{\"audio\":{\"metadataoptions\":" +
        "{\"sentenceBoundaryEnabled\":\"false\",\"wordBoundaryEnabled\":\"false\"}," +
        "\"outputFormat\":\"audio-24khz-48kbitrate-mono-mp3\"}}}}";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);
    private readonly string _muid = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    /// <param name="voice">Короткое имя, например ru-RU-SvetlanaNeural.</param>
    /// <param name="ratePercent">Скорость в процентах относительно обычной.</param>
    /// <param name="pitchHz">Сдвиг тона в герцах.</param>
    public async Task<byte[]> SynthesizeAsync(string text, string voice, int ratePercent, int pitchHz,
                                              CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        var token = timeout.Token;

        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Pragma", "no-cache");
        socket.Options.SetRequestHeader("Cache-Control", "no-cache");
        socket.Options.SetRequestHeader("Origin", "chrome-extension://jdiccldimpdaibmpdkjnbmckianbfold");
        socket.Options.SetRequestHeader("User-Agent",
            $"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) " +
            $"Chrome/{ChromiumVersion.Split('.')[0]}.0.0.0 Safari/537.36 Edg/{ChromiumVersion.Split('.')[0]}.0.0.0");
        socket.Options.SetRequestHeader("Accept-Language", "ru-RU,ru;q=0.9,en;q=0.8");
        socket.Options.SetRequestHeader("Cookie", $"muid={_muid};");

        var uri = new Uri($"{Endpoint}?TrustedClientToken={TrustedClientToken}" +
                          $"&Sec-MS-GEC={SecurityToken()}&Sec-MS-GEC-Version=1-{ChromiumVersion}" +
                          $"&ConnectionId={Guid.NewGuid():N}");
        await socket.ConnectAsync(uri, token);

        var timestamp = Timestamp();
        await SendAsync(socket,
            $"X-Timestamp:{timestamp}\r\nContent-Type:application/json; charset=utf-8\r\n" +
            $"Path:speech.config\r\n\r\n{ConfigJson}\r\n", token);
        await SendAsync(socket,
            $"X-RequestId:{Guid.NewGuid():N}\r\nContent-Type:application/ssml+xml\r\n" +
            $"X-Timestamp:{timestamp}Z\r\nPath:ssml\r\n\r\n{Ssml(text, voice, ratePercent, pitchHz)}", token);

        using var audio = new MemoryStream();
        var buffer = new byte[16 * 1024];
        while (true)
        {
            using var message = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token);
                if (result.MessageType == WebSocketMessageType.Close)
                    throw new IOException("Сервис речи закрыл соединение.");
                message.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            var data = message.ToArray();
            if (result.MessageType == WebSocketMessageType.Text)
            {
                if (Encoding.UTF8.GetString(data).Contains("Path:turn.end", StringComparison.Ordinal)) break;
                continue;
            }

            // Двоичное сообщение: 2 байта — длина заголовка, затем заголовок и сам звук
            if (data.Length < 2) continue;
            var headerLength = (data[0] << 8) | data[1];
            if (2 + headerLength > data.Length) continue;
            var header = Encoding.UTF8.GetString(data, 2, headerLength);
            if (header.Contains("Path:audio", StringComparison.Ordinal))
                audio.Write(data, 2 + headerLength, data.Length - 2 - headerLength);
        }

        try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None); }
        catch (WebSocketException) { }

        if (audio.Length == 0) throw new IOException("Сервис речи не вернул звук.");
        return audio.ToArray();
    }

    /// <summary>Полное имя голоса: ru-RU-SvetlanaNeural → «… (ru-RU, SvetlanaNeural)».</summary>
    private static string FullVoiceName(string voice)
    {
        var parts = voice.Split('-', 3);
        return parts.Length == 3
            ? $"Microsoft Server Speech Text to Speech Voice ({parts[0]}-{parts[1]}, {parts[2]})"
            : voice;
    }

    private static string Ssml(string text, string voice, int ratePercent, int pitchHz)
    {
        var rate = ratePercent.ToString("+0;-0", CultureInfo.InvariantCulture);
        var pitch = pitchHz.ToString("+0;-0", CultureInfo.InvariantCulture);
        var clean = new string(text.Where(c => !char.IsControl(c)).ToArray());
        // Язык мультиязычные голоса определяют сами по тексту
        return "<speak version='1.0' xmlns='http://www.w3.org/2001/10/synthesis' xml:lang='en-US'>" +
               $"<voice name='{FullVoiceName(voice)}'>" +
               $"<prosody pitch='{pitch}Hz' rate='{rate}%' volume='+0%'>{SecurityElement.Escape(clean)}</prosody>" +
               "</voice></speak>";
    }

    /// <summary>Подпись запроса: SHA-256 от времени (с шагом 5 минут) и ключа клиента.</summary>
    private static string SecurityToken()
    {
        var ticks = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 11_644_473_600L;   // от 1601 года
        ticks -= ticks % 300;
        ticks *= 10_000_000;                                                       // в интервалах по 100 нс
        var bytes = Encoding.ASCII.GetBytes(ticks.ToString(CultureInfo.InvariantCulture) + TrustedClientToken);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private static string Timestamp() =>
        DateTime.UtcNow.ToString("ddd MMM dd yyyy HH:mm:ss 'GMT+0000 (Coordinated Universal Time)'",
                                 CultureInfo.InvariantCulture);

    private static Task SendAsync(ClientWebSocket socket, string text, CancellationToken ct) =>
        socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(text)),
                         WebSocketMessageType.Text, endOfMessage: true, ct);
}
