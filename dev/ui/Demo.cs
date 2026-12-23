using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using BetterClipboard.Windows.Imaging;

namespace BetterClipboard.App.Dev;

/// <summary>An invented history for the scenarios and the README's pictures.</summary>
internal static class Demo
{
    private const string Work = "Work";
    private const string Snippets = "Snippets";

    public static readonly (string Name, string Glyph)[] Groups = [(Work, "\uE821"), (Snippets, "\uE943")];

    /// <summary>Newest first.</summary>
    private static readonly (string App, string Text, string? Group, bool Pinned)[] Texts =
    [
        ("Outlook", "Lunch on Thursday at 12:30? The new place on Harbour Street has a table by the window.", null, false),
        ("Visual Studio Code", "SELECT customer, sum(total) AS spent\r\nFROM orders\r\nWHERE placed_on >= '2026-01-01'\r\nGROUP BY customer\r\nORDER BY spent DESC;", Snippets, false),
        ("Microsoft Edge", "https://learn.microsoft.com/windows/apps/winui/winui3/", null, false),
        ("Figma", "#2F7D6B", null, false),
        ("Outlook", "Kind regards,\r\nAlex Morgan\r\nGarden planning, Northwind", Work, true),
        ("Explorer", @"C:\Projects\Garden\plans\beds-2026.xlsx", Work, false),
        ("Win+R", "shell:startup", null, false),
        ("Notepad", "## Before the garden opens\r\n\r\n- [x] Order the seedlings\r\n- [x] Repair the greenhouse door\r\n- [ ] Print the new map\r\n- [ ] Ask Sam about the **water tank**", Work, false),
        ("Windows Terminal", "Get-ChildItem -Recurse -Filter *.log | Where-Object Length -gt 10MB | Remove-Item -WhatIf", Snippets, false),
        ("Word", "The garden is open every day from nine until dusk. In spring the lower paths can be wet, so please bring shoes that do not mind it. Dogs are welcome on a lead everywhere but in the walled garden, where the hens live.", null, false),
        ("Visual Studio Code", "def median(values):\n    ordered = sorted(values)\n    middle = len(ordered) // 2\n    if len(ordered) % 2:\n        return ordered[middle]\n    return (ordered[middle - 1] + ordered[middle]) / 2", Snippets, false),
        ("Microsoft Edge", "https://www.kew.org/wakehurst/whats-at-wakehurst/seed-bank", null, false),
        ("Excel", "Bed\tPlant\tRows\r\nA1\tBroad beans\t6\r\nA2\tOnions\t8\r\nB1\tStrawberries\t5", Work, false),
        ("Microsoft Edge", "4111 Harbour Street, second floor", null, false),
        ("Win+R", "%temp%", null, false),
        ("Teams", "Call moved to 15:00, same link.", null, false),
        ("Notepad", "RG-2026-0417", null, false),
        ("Microsoft Edge", "https://en.wikipedia.org/wiki/Companion_planting", null, false),
        ("Visual Studio Code", "{\r\n  \"name\": \"garden-map\",\r\n  \"version\": \"2.4.0\",\r\n  \"private\": true\r\n}", null, false),
        ("Win+R", "ncpa.cpl", null, false),
        ("Word", "Thank you for your letter of 3 March. We would be glad to welcome the school again this summer.", null, false),
    ];

    public static async Task SeedAsync(AppController app)
    {
        var members = Groups.ToDictionary(group => group.Name, _ => new List<long>());
        var time = DateTimeOffset.UtcNow.AddHours(-30);
        var step = (DateTimeOffset.UtcNow.AddMinutes(-9) - time) / Texts.Length;
        for (int i = Texts.Length - 1; i >= 0; i--, time += step)
        {
            var (from, text, group, pinned) = Texts[i];
            var added = await AddAsync(new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(text)), from, pinned, from == "Win+R" ? ClipOrigin.RunDialog : ClipOrigin.Captured);
            if (group is not null)
            {
                members[group].Add(added.Id);
            }

            if (i is 16 or 8)
            {
                await AddPictureAsync(i == 16 ? 720 : 1000, i == 16 ? 900 : 560, i == 16 ? Dusk : Chart);
            }
        }

        await AddAsync(new ClipFormatData(ClipFormatNames.HDrop, DropFilesCodec.Encode([@"C:\Projects\Garden\map.pdf", @"C:\Projects\Garden\photos\pond.jpg", @"C:\Projects\Garden\photos\gate.jpg"])), "Explorer");
        time += TimeSpan.FromMinutes(5);
        await AddPictureAsync(1280, 720, Day);
        foreach (var (name, glyph) in Groups)
        {
            await app.History.AddToGroupAsync(members[name], (await app.History.CreateGroupAsync(name, glyph)).Id);
        }

        async Task<ClipEntry> AddAsync(ClipFormatData format, string from, bool pinned = false, ClipOrigin origin = ClipOrigin.Captured) =>
            (await app.History.AddAsync(new ClipCapture
            {
                Formats = [format],
                CapturedAtUtc = time,
                Source = new SourceAppInfo(from, null, from),
                Origin = origin,
                Pin = pinned,
            }))!;

        async Task AddPictureAsync(int width, int height, Func<double, double, uint> color) =>
            await AddAsync(await DrawAsync(width, height, color), "Snipping Tool");
    }

    public static async Task AddPictureAsync(AppController app, int width, int height) => await app.History.AddAsync(new ClipCapture
    {
        Formats = [await DrawAsync(width, height, Day)],
        CapturedAtUtc = DateTimeOffset.UtcNow,
        Source = new SourceAppInfo("Snipping Tool", null, "Snipping Tool"),
    });

    /// <summary>Writing in one color on nothing, as logos and formulas are copied.</summary>
    public static async Task AddWritingAsync(AppController app, uint ink) => await app.History.AddAsync(new ClipCapture
    {
        Formats = [await DrawAsync(520, 150, (x, y) => y is > 0.3 and < 0.7 && (x * 26 % 2 < 0.5 || (y is > 0.45 and < 0.55 && x * 26 % 4 < 2)) ? ink : 0, opaque: 0)],
        CapturedAtUtc = DateTimeOffset.UtcNow,
        Source = new SourceAppInfo("Editor", null, "Editor"),
    });

    private static async Task<ClipFormatData> DrawAsync(int width, int height, Func<double, double, uint> color, uint opaque = 0xFF000000)
    {
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                BitConverter.TryWriteBytes(pixels.AsSpan((y * width + x) * 4), opaque | color((double)x / width, (double)y / height));
            }
        }

        return new ClipFormatData(ClipFormatNames.Png, await ImageCodec.ToPngAsync(DibImage.ToBmpFile(DibImage.CreateDibV5(pixels, width, height)), CancellationToken.None));
    }

    private static uint Day(double x, double y) => Hills(x, y, (0x6FB7E9, 0xE9F4F5), (0.74, 0.24, 0.055), 0xFFF1B8, [0x8FB9A8, 0x5C9A7C, 0x2F7D6B]);

    private static uint Dusk(double x, double y) => Hills(x, y, (0x2B2350, 0xF08A5D), (0.34, 0.42, 0.08), 0xFFD9A0, [0x6A4C7D, 0x46325F, 0x231B3A]);

    private static uint Hills(double x, double y, (uint Top, uint Bottom) sky, (double X, double Y, double Size) sun, uint light, uint[] hills)
    {
        for (int i = hills.Length - 1; i >= 0; i--)
        {
            if (y > 0.52 + (0.15 * i) - (0.09 * Math.Sin((x * (5 - i)) + (i * 2.1))) - (0.02 * Math.Sin(x * (17 + (i * 6)))))
            {
                return hills[i];
            }
        }

        return Math.Sqrt(Math.Pow((x - sun.X) * 1.4, 2) + Math.Pow(y - sun.Y, 2)) < sun.Size ? light : Mix(sky.Top, sky.Bottom, y / 0.7);
    }

    private static uint Chart(double x, double y)
    {
        double[] bars = [0.31, 0.42, 0.38, 0.55, 0.61, 0.57, 0.72, 0.8];
        double column = (x - 0.08) / 0.86 * bars.Length;
        if (column >= 0 && column < bars.Length && column % 1 is > 0.18 and < 0.82 && y < 0.88 && y > 0.88 - (bars[(int)column] * 0.92))
        {
            return column >= 6 ? 0x2F7D6Bu : 0x9CC7BBu;
        }

        return x is > 0.06 and < 0.96 && ((0.88 - y) % 0.184 is >= 0 and < 0.004) ? 0xD5DAD9u : 0xFBFCFCu;
    }

    private static uint Mix(uint from, uint to, double share)
    {
        share = Math.Clamp(share, 0, 1);
        uint Part(int shift) => (uint)(((from >> shift) & 0xFF) + ((((to >> shift) & 0xFF) - (double)((from >> shift) & 0xFF)) * share)) << shift;
        return Part(16) | Part(8) | Part(0);
    }
}
