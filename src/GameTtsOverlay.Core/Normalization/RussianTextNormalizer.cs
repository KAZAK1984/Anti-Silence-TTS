using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace GameTtsOverlay.Core.Normalization;

/// <summary>
/// Prepares Russian gaming chat text for Silero TTS by converting numbers to Russian words,
/// translating common gaming anglicisms, transliterating remaining Latin tokens, and stripping
/// unsupported punctuation/symbols.
/// </summary>
public static partial class RussianTextNormalizer
{
    private static readonly Dictionary<string, string> GamingDictionary = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mid"] = "мид",
        ["gg"] = "гэгэ",
        ["wp"] = "вэпэ",
        ["ggwp"] = "гэгэ вэпэ",
        ["glhf"] = "гэл хэфэ",
        ["gl"] = "удачи",
        ["hf"] = "весёлой игры",
        ["push"] = "пуш",
        ["rush"] = "раш",
        ["def"] = "деф",
        ["defend"] = "дефенд",
        ["save"] = "сейв",
        ["eco"] = "эко",
        ["force"] = "форс",
        ["drop"] = "дроп",
        ["buy"] = "бай",
        ["heal"] = "хил",
        ["res"] = "рес",
        ["ult"] = "ульт",
        ["hp"] = "хэпэ",
        ["mp"] = "эмпэ",
        ["cd"] = "кадэ",
        ["kd"] = "кадэ",
        ["afk"] = "афк",
        ["brb"] = "бээрбэ",
        ["ez"] = "изи",
        ["nt"] = "найс трай",
        ["ns"] = "найс шот",
        ["gj"] = "хорош",
        ["nice"] = "найс",
        ["cs"] = "каэс",
        ["pd"] = "пэдэ",
        ["ds"] = "дээс",
        ["bf"] = "бээф",
        ["mmr"] = "эмэмэр",
        ["rpg"] = "эрпэгэ",
        ["lvl"] = "левел",
        ["xp"] = "экспа",
        ["wtf"] = "вэтээф",
        ["btw"] = "бэтэвэ",
        ["omg"] = "оэмгэ",
        ["lfg"] = "элэфгэ",
        ["smoke"] = "смок",
        ["flash"] = "флэш",
        ["molotov"] = "молотов",
        ["molly"] = "молик",
        ["plant"] = "плэнт",
        ["defuse"] = "дефьюз",
        ["clutch"] = "клатч",
        ["ace"] = "эйс",
        ["peek"] = "пик",
        ["info"] = "инфа",
        ["ct"] = "катэ",
        ["tt"] = "тэтэ",
        ["awp"] = "авп",
        ["rosh"] = "рошан",
        ["roshan"] = "рошан",
        ["gank"] = "ганк",
        ["top"] = "топ",
        ["bot"] = "бот",
        ["jungle"] = "лес",
        ["support"] = "саппорт",
        ["carry"] = "керри",
        ["tank"] = "танк",
        ["dps"] = "дэпээс",
        ["buff"] = "бафф",
        ["nerf"] = "нерф",
        ["loot"] = "лут",
        ["respawn"] = "респаун",
        ["spawn"] = "спаун",
        ["ping"] = "пинг",
        ["lag"] = "лаг",
        ["fps"] = "эфпээс",
        ["aim"] = "аим",
        ["fake"] = "фейк",
        ["rotate"] = "ротейт",
        ["split"] = "сплит",
        ["baron"] = "барон",
        ["dragon"] = "дракон",
        ["bait"] = "бейт",
        ["camp"] = "кемп",
        ["aggro"] = "агро",
        ["focus"] = "фокус",
        ["stun"] = "стан",
        ["silence"] = "сайленс",
        ["ward"] = "вард",
        ["tp"] = "тэпэ",
        ["ss"] = "эсэс",
        ["ok"] = "окей",
        ["okay"] = "окей",
        ["sry"] = "сорри",
        ["sorry"] = "сорри",
        ["go"] = "го",
        ["stop"] = "стоп",
        ["wait"] = "вейт",
        ["back"] = "бэк",
        ["bro"] = "бро",
        ["frag"] = "фраг",
        ["assist"] = "ассист",
        ["solo"] = "соло",
        ["team"] = "тим",
        ["boss"] = "босс",
        ["aggroed"] = "сагрился",
        ["a"] = "а",
        ["b"] = "бэ",
        ["c"] = "цэ"
    };

    private static readonly (string Latin, string Cyrillic)[] PhoneticRules =
    [
        ("shch", "щ"),
        ("sch", "щ"),
        ("tion", "шн"),
        ("sion", "жн"),
        ("tch", "тч"),
        ("ch", "ч"),
        ("sh", "ш"),
        ("zh", "ж"),
        ("kh", "х"),
        ("ts", "ц"),
        ("yu", "ю"),
        ("ya", "я"),
        ("yo", "ё"),
        ("ye", "е"),
        ("th", "з"),
        ("ph", "ф"),
        ("ck", "к"),
        ("qu", "кв"),
        ("oo", "у"),
        ("ee", "и"),
        ("ea", "и"),
        ("ai", "эй"),
        ("ay", "эй"),
        ("ey", "ей"),
        ("oy", "ой"),
        ("ou", "ау"),
        ("ow", "ау"),
        ("a", "а"),
        ("b", "б"),
        ("c", "к"),
        ("d", "д"),
        ("e", "е"),
        ("f", "ф"),
        ("g", "г"),
        ("h", "х"),
        ("i", "и"),
        ("j", "дж"),
        ("k", "к"),
        ("l", "л"),
        ("m", "м"),
        ("n", "н"),
        ("o", "о"),
        ("p", "п"),
        ("q", "к"),
        ("r", "р"),
        ("s", "с"),
        ("t", "т"),
        ("u", "у"),
        ("v", "в"),
        ("w", "в"),
        ("x", "кс"),
        ("y", "й"),
        ("z", "з")
    ];

    private static readonly string[] UnitsMasc =
    [
        "", "один", "два", "три", "четыре", "пять", "шесть", "семь", "восемь", "девять",
        "десять", "одиннадцать", "двенадцать", "тринадцать", "четырнадцать", "пятнадцать",
        "шестнадцать", "семнадцать", "восемнадцать", "девятнадцать"
    ];

    private static readonly string[] UnitsFem =
    [
        "", "одна", "две", "три", "четыре", "пять", "шесть", "семь", "восемь", "девять",
        "десять", "одиннадцать", "двенадцать", "тринадцать", "четырнадцать", "пятнадцать",
        "шестнадцать", "семнадцать", "восемнадцать", "девятнадцать"
    ];

    private static readonly string[] Tens =
    [
        "", "", "двадцать", "тридцать", "сорок", "пятьдесят", "шестьдесят", "семьдесят", "восемьдесят", "девяносто"
    ];

    private static readonly string[] Hundreds =
    [
        "", "сто", "двести", "триста", "четыреста", "пятьсот", "шестьсот", "семьсот", "восемьсот", "девятьсот"
    ];

    private static readonly Dictionary<string, string> ConsonantAcronymOverrides = new(StringComparer.OrdinalIgnoreCase)
    {
        ["хп"] = "хэпэ",
        ["лвл"] = "левел",
        ["кд"] = "кадэ",
        ["кт"] = "катэ",
        ["тт"] = "тэтэ",
        ["тп"] = "тэпэ",
        ["гг"] = "гэгэ",
        ["вп"] = "вэпэ",
        ["дпс"] = "дэпээс",
        ["фпс"] = "эфпээс",
        ["хз"] = "хазэ"
    };

    private static readonly HashSet<string> ConsonantInterjections = new(StringComparer.OrdinalIgnoreCase)
    {
        "хм", "гм", "тс", "тсс", "тссс", "бр", "брр", "бррр", "пф", "пфф", "пффф", "кхм", "шш", "шшш", "гмгм"
    };

    private static readonly Dictionary<char, string> RussianConsonantLetterNames = new()
    {
        ['б'] = "бэ",
        ['в'] = "вэ",
        ['г'] = "гэ",
        ['д'] = "дэ",
        ['ж'] = "жэ",
        ['з'] = "зэ",
        ['й'] = "йот",
        ['к'] = "ка",
        ['л'] = "эл",
        ['м'] = "эм",
        ['н'] = "эн",
        ['п'] = "пэ",
        ['р'] = "эр",
        ['с'] = "эс",
        ['т'] = "тэ",
        ['ф'] = "эф",
        ['х'] = "ха",
        ['ц'] = "цэ",
        ['ч'] = "че",
        ['ш'] = "ша",
        ['щ'] = "ща"
    };

    [GeneratedRegex(@"(?<=[\p{L}])(?=\d)|(?<=\d)(?=[\p{L}])", RegexOptions.Compiled)]
    private static partial Regex LetterDigitBoundaryRegex();

    [GeneratedRegex(@"(?<![а-яА-ЯёЁ])[бвгджзйклмнпрстфхцчшщБВГДЖЗЙКЛМНПРСТФХЦЧШЩ]{2,5}(?![а-яА-ЯёЁ])", RegexOptions.Compiled)]
    private static partial Regex ConsonantAcronymRegex();

    [GeneratedRegex(@"(?<!\w)-?\d+(?:[.,]\d+)?", RegexOptions.Compiled)]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"[A-Za-z]+", RegexOptions.Compiled)]
    private static partial Regex LatinWordRegex();

    [GeneratedRegex(@"[^а-яА-ЯёЁ\s.,!?\-:;]", RegexOptions.Compiled)]
    private static partial Regex UnsupportedCharsRegex();

    [GeneratedRegex(@"[^а-яА-ЯёЁ0-9\s.,!?\-:;]", RegexOptions.Compiled)]
    private static partial Regex UnsupportedCharsKeepDigitsRegex();

    [GeneratedRegex(@"\s{2,}", RegexOptions.Compiled)]
    private static partial Regex MultiWhitespaceRegex();

    [GeneratedRegex(@"([.,!?;:])\1+", RegexOptions.Compiled)]
    private static partial Regex DuplicatePunctuationRegex();

    /// <summary>
    /// Normalizes Russian gaming text for Silero TTS.
    /// Pass convertNumbers=false when delegating grammatical numeral agreement and ё-restoration
    /// to the Python pymorphy3 worker.
    /// </summary>
    public static string Normalize(string input) => Normalize(input, convertNumbers: true);

    public static string Normalize(string input, bool convertNumbers)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var text = input.Trim();

        // Replace common inline symbols with spoken equivalents before stripping.
        text = text
            .Replace("+", " плюс ", StringComparison.Ordinal)
            .Replace("%", " процент ", StringComparison.Ordinal)
            .Replace("&", " и ", StringComparison.Ordinal)
            .Replace("—", "-", StringComparison.Ordinal)
            .Replace("–", "-", StringComparison.Ordinal);

        // 0. Split glued letter-digit tokens ("пд2" -> "пд 2", "кс2" -> "кс 2", "2в1" -> "2 в 1").
        text = LetterDigitBoundaryRegex().Replace(text, " ");

        // 1. Convert numbers (integers, negative integers, decimals) to Russian words unless deferred to pymorphy3.
        if (convertNumbers)
        {
            text = NumberRegex().Replace(text, match => ConvertNumericToken(match.Value));
        }

        // 2. Replace Latin tokens using the gaming dictionary or phonetic transliteration.
        text = LatinWordRegex().Replace(text, match =>
        {
            var token = match.Value;
            if (GamingDictionary.TryGetValue(token, out var mapped))
            {
                return mapped;
            }

            return TransliterateLatin(token);
        });

        // 3. Expand Russian consonant-only acronyms (2..5 letters like "пд" -> "пэдэ", "кс" -> "каэс", "дс" -> "дээс").
        text = ExpandConsonantAcronyms(text);

        // 4. Remove unsupported symbols that Silero silently drops or chokes on.
        text = convertNumbers
            ? UnsupportedCharsRegex().Replace(text, " ")
            : UnsupportedCharsKeepDigitsRegex().Replace(text, " ");
        text = DuplicatePunctuationRegex().Replace(text, "$1");
        text = MultiWhitespaceRegex().Replace(text, " ").Trim();

        return text;
    }

    /// <summary>
    /// Expands 2..5 letter Russian consonant-only abbreviations using authentic Russian letter names
    /// ("пд" -> "пэдэ", "кс" -> "каэс", "дс" -> "дээс", "ммр" -> "эмэмэр") while leaving
    /// single-letter prepositions ("в", "с", "к") and interjections ("хм", "тсс", "брр") untouched.
    /// </summary>
    public static string ExpandConsonantAcronyms(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return input;
        }

        return ConsonantAcronymRegex().Replace(input, match =>
        {
            var token = match.Value;
            if (ConsonantInterjections.Contains(token))
            {
                return token;
            }

            if (ConsonantAcronymOverrides.TryGetValue(token, out var special))
            {
                return special;
            }

            var sb = new StringBuilder(token.Length * 3);
            foreach (var ch in token.ToLowerInvariant())
            {
                if (RussianConsonantLetterNames.TryGetValue(ch, out var syllable))
                {
                    sb.Append(syllable);
                }
            }

            return sb.Length > 0 ? sb.ToString() : token;
        });
    }

    /// <summary>
    /// Converts a signed integer into Russian cardinal words.
    /// </summary>
    public static string NumberToWords(long number)
    {
        if (number == 0)
        {
            return "ноль";
        }

        if (number < 0)
        {
            return number == long.MinValue
                ? SpellDigits(number.ToString(CultureInfo.InvariantCulture))
                : $"минус {NumberToWords(-number)}";
        }

        if (number >= 1_000_000_000_000L)
        {
            return SpellDigits(number.ToString(CultureInfo.InvariantCulture));
        }

        var parts = new List<string>();

        var billions = number / 1_000_000_000L;
        if (billions > 0)
        {
            parts.Add(TripletToWords((int)billions, feminine: false));
            parts.Add(ChoosePlural((int)billions, "миллиард", "миллиарда", "миллиардов"));
            number %= 1_000_000_000L;
        }

        var millions = number / 1_000_000L;
        if (millions > 0)
        {
            parts.Add(TripletToWords((int)millions, feminine: false));
            parts.Add(ChoosePlural((int)millions, "миллион", "миллиона", "миллионов"));
            number %= 1_000_000L;
        }

        var thousands = number / 1_000L;
        if (thousands > 0)
        {
            parts.Add(TripletToWords((int)thousands, feminine: true));
            parts.Add(ChoosePlural((int)thousands, "тысяча", "тысячи", "тысяч"));
            number %= 1_000L;
        }

        if (number > 0)
        {
            parts.Add(TripletToWords((int)number, feminine: false));
        }

        return string.Join(" ", parts.Where(p => !string.IsNullOrEmpty(p)));
    }

    private static string ConvertNumericToken(string token)
    {
        var sepIndex = token.IndexOfAny(['.', ',']);
        if (sepIndex < 0)
        {
            return long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
                ? NumberToWords(n)
                : SpellDigits(token);
        }

        var intPartStr = token[..sepIndex];
        var fracPartStr = token[(sepIndex + 1)..];

        var negative = intPartStr.StartsWith('-');
        if (negative)
        {
            intPartStr = intPartStr[1..];
        }

        var intWords = long.TryParse(intPartStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intVal)
            ? NumberToWords(intVal)
            : SpellDigits(intPartStr);

        var fracWords = long.TryParse(fracPartStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var fracVal)
            ? (fracPartStr.StartsWith('0') && fracPartStr.Length > 1 ? SpellDigits(fracPartStr) : NumberToWords(fracVal))
            : SpellDigits(fracPartStr);

        var prefix = negative ? "минус " : string.Empty;
        return $"{prefix}{intWords} и {fracWords}";
    }

    private static string TripletToWords(int value, bool feminine)
    {
        var words = new List<string>(3);
        var h = value / 100;
        var rem = value % 100;

        if (h > 0)
        {
            words.Add(Hundreds[h]);
        }

        if (rem >= 20)
        {
            words.Add(Tens[rem / 10]);
            var u = rem % 10;
            if (u > 0)
            {
                words.Add(feminine ? UnitsFem[u] : UnitsMasc[u]);
            }
        }
        else if (rem > 0)
        {
            words.Add(feminine ? UnitsFem[rem] : UnitsMasc[rem]);
        }

        return string.Join(" ", words);
    }

    private static string ChoosePlural(int number, string form1, string form2, string form5)
    {
        var mod100 = number % 100;
        if (mod100 is >= 11 and <= 19)
        {
            return form5;
        }

        return (number % 10) switch
        {
            1 => form1,
            2 or 3 or 4 => form2,
            _ => form5
        };
    }

    private static string SpellDigits(string raw)
    {
        var parts = new List<string>(raw.Length);
        foreach (var ch in raw)
        {
            if (ch == '-')
            {
                parts.Add("минус");
            }
            else if (ch is >= '0' and <= '9')
            {
                parts.Add(NumberToWords(ch - '0'));
            }
        }

        return string.Join(" ", parts);
    }

    private static string TransliterateLatin(string token)
    {
        var lower = token.ToLowerInvariant();
        var sb = new StringBuilder(lower.Length * 2);
        var i = 0;

        while (i < lower.Length)
        {
            var matched = false;
            foreach (var (latin, cyrillic) in PhoneticRules)
            {
                if (i + latin.Length <= lower.Length &&
                    string.Compare(lower, i, latin, 0, latin.Length, StringComparison.Ordinal) == 0)
                {
                    sb.Append(cyrillic);
                    i += latin.Length;
                    matched = true;
                    break;
                }
            }

            if (!matched)
            {
                i++;
            }
        }

        return sb.ToString();
    }
}
