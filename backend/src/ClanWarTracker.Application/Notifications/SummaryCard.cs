using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ClanWarTracker.Application.Notifications;

/// <summary>
/// Картинка-итог для чата клана: итог дня или недели КВ. Всё, что на ней написано,
/// считает отправитель и кладёт в саму ссылку - рисовалке не нужно заново собирать
/// снимки и дельты. Ссылка подписана ключом бота: без подписи по нашему адресу можно
/// было бы нарисовать любой текст в нашем оформлении.
/// </summary>
public record SummaryCard(
    string Badge, string Title, string Subtitle, string Big, string BigLabel,
    List<SummaryCard.Tile> Tiles, List<SummaryCard.Row> Top)
{
    public record Tile(string Value, string Label);
    public record Row(string Name, string Value);

    // Кириллица - как есть, а не \uXXXX: иначе ссылка с именами вырастает вдвое
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Токен для ссылки: данные base64url и 16 символов подписи через точку.</summary>
    public static string Encode(SummaryCard card, string key)
    {
        var body = Base64Url(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(card, Json)));
        return $"{body}.{Sign(body, key)}";
    }

    /// <summary>Карточка из токена. null - токен испорчен или подписан не нами.</summary>
    public static SummaryCard? Decode(string token, string key)
    {
        var dot = token.LastIndexOf('.');
        if (dot <= 0) return null;
        var body = token[..dot];
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Sign(body, key)), Encoding.ASCII.GetBytes(token[(dot + 1)..])))
            return null;
        try
        {
            var s = body.Replace('-', '+').Replace('_', '/');
            s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
            return JsonSerializer.Deserialize<SummaryCard>(Convert.FromBase64String(s), Json);
        }
        catch { return null; }
    }

    private static string Sign(string body, string key)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes("card:" + key));
        return Convert.ToHexString(hmac.ComputeHash(Encoding.ASCII.GetBytes(body)))[..16].ToLowerInvariant();
    }

    private static string Base64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
