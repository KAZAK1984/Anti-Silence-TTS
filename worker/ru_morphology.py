#!/usr/bin/env python3
"""Offline Russian morphological normalizer for Silero TTS.

Uses pymorphy3 (OpenCorpora dictionary) to:
1. Convert numbers into grammatically agreed Russian numerals (gender + case):
   - "у нас есть 2 лопаты" -> "у нас есть две лопаты"
   - "1 пушка" -> "одна пушка"
   - "у 2 лопат" -> "у двух лопат"
   - "с 2 лопатами" -> "с двумя лопатами"
   - "2 большие башни" -> "две большие башни"
2. Restore unambiguous 'ё' spellings ("еще" -> "ещё", "вертолет" -> "вертолёт")
   without touching ambiguous homographs ("все"/"всё", "небо"/"нёбо").
"""

from __future__ import annotations

import re
from typing import Dict, List, Optional, Tuple

try:
    import pymorphy3  # type: ignore

    _HAS_PYMORPHY3 = True
except Exception:
    pymorphy3 = None  # type: ignore
    _HAS_PYMORPHY3 = False


_UNITS_MASC = [
    "", "один", "два", "три", "четыре", "пять", "шесть", "семь", "восемь", "девять",
    "десять", "одиннадцать", "двенадцать", "тринадцать", "четырнадцать", "пятнадцать",
    "шестнадцать", "семнадцать", "восемнадцать", "девятнадцать",
]
_UNITS_FEM = [
    "", "одна", "две", "три", "четыре", "пять", "шесть", "семь", "восемь", "девять",
    "десять", "одиннадцать", "двенадцать", "тринадцать", "четырнадцать", "пятнадцать",
    "шестнадцать", "семнадцать", "восемнадцать", "девятнадцать",
]
_UNITS_NEUT = [
    "", "одно", "два", "три", "четыре", "пять", "шесть", "семь", "восемь", "девять",
    "десять", "одиннадцать", "двенадцать", "тринадцать", "четырнадцать", "пятнадцать",
    "шестнадцать", "семнадцать", "восемнадцать", "девятнадцать",
]
_TENS = [
    "", "", "двадцать", "тридцать", "сорок", "пятьдесят", "шестьдесят", "семьдесят", "восемьдесят", "девяносто",
]
_HUNDREDS = [
    "", "сто", "двести", "триста", "четыреста", "пятьсот", "шестьсот", "семьсот", "восемьсот", "девятьсот",
]

# Prepositions strongly governing a specific grammatical case for a following numeral phrase.
_PREPOSITION_CASES: Dict[str, Tuple[str, ...]] = {
    "без": ("gent",),
    "у": ("gent",),
    "от": ("gent",),
    "из": ("gent",),
    "до": ("gent",),
    "для": ("gent",),
    "около": ("gent",),
    "после": ("gent",),
    "кроме": ("gent",),
    "против": ("gent",),
    "из-за": ("gent",),
    "к": ("datv",),
    "ко": ("datv",),
    "по": ("datv", "accs", "loct"),
    "с": ("ablt", "gent"),
    "со": ("ablt", "gent"),
    "над": ("ablt",),
    "под": ("ablt", "accs"),
    "перед": ("ablt",),
    "между": ("ablt", "gent"),
    "за": ("ablt", "accs"),
    "о": ("loct",),
    "об": ("loct",),
    "обо": ("loct",),
    "при": ("loct",),
    "в": ("loct", "accs"),
    "во": ("loct", "accs"),
    "на": ("loct", "accs"),
}

_TOKEN_RE = re.compile(r"-?\d+(?:[.,]\d+)?|[а-яА-ЯёЁ-]+|[^а-яА-ЯёЁ\d-]+")
_NUM_RE = re.compile(r"^-?\d+(?:[.,]\d+)?$")
_CYR_WORD_RE = re.compile(r"^[а-яА-ЯёЁ]+$")


def _choose_plural(number: int, f1: str, f2: str, f5: str) -> str:
    mod100 = abs(number) % 100
    if 11 <= mod100 <= 19:
        return f5
    mod10 = abs(number) % 10
    if mod10 == 1:
        return f1
    if 2 <= mod10 <= 4:
        return f2
    return f5


def _triplet_to_words(value: int, gender: str = "masc") -> List[str]:
    words: List[str] = []
    h = value // 100
    rem = value % 100
    if h > 0:
        words.append(_HUNDREDS[h])
    units = _UNITS_FEM if gender == "femn" else (_UNITS_NEUT if gender == "neut" else _UNITS_MASC)
    if rem >= 20:
        words.append(_TENS[rem // 10])
        u = rem % 10
        if u > 0:
            words.append(units[u])
    elif rem > 0:
        words.append(units[rem])
    return words


def integer_to_russian_words(number: int, gender: str = "masc") -> List[str]:
    if number == 0:
        return ["ноль"]
    if number < 0:
        return ["минус"] + integer_to_russian_words(-number, gender=gender)
    if number >= 1_000_000_000_000:
        return [_UNITS_MASC[int(ch)] if ch != "0" else "ноль" for ch in str(number)]

    parts: List[str] = []
    billions = number // 1_000_000_000
    if billions > 0:
        parts.extend(_triplet_to_words(billions, "masc"))
        parts.append(_choose_plural(billions, "миллиард", "миллиарда", "миллиардов"))
        number %= 1_000_000_000

    millions = number // 1_000_000
    if millions > 0:
        parts.extend(_triplet_to_words(millions, "masc"))
        parts.append(_choose_plural(millions, "миллион", "миллиона", "миллионов"))
        number %= 1_000_000

    thousands = number // 1_000
    if thousands > 0:
        parts.extend(_triplet_to_words(thousands, "femn"))
        parts.append(_choose_plural(thousands, "тысяча", "тысячи", "тысяч"))
        number %= 1_000

    if number > 0:
        parts.extend(_triplet_to_words(number, gender))

    return [p for p in parts if p]


class RussianMorphNormalizer:
    """Thread-safe morphological normalizer backed by pymorphy3."""

    def __init__(self) -> None:
        self._morph = pymorphy3.MorphAnalyzer() if _HAS_PYMORPHY3 else None
        self._yo_cache: Dict[str, str] = {}

    @property
    def is_available(self) -> bool:
        return self._morph is not None

    def normalize(self, text: str) -> str:
        if not text:
            return text

        tokens = _TOKEN_RE.findall(text)
        if not tokens:
            return text

        # Step 1: Convert numeric tokens with grammatical gender & case agreement.
        out_tokens = list(tokens)
        for i, tok in enumerate(tokens):
            if _NUM_RE.match(tok):
                out_tokens[i] = self._convert_number_in_context(tokens, i)

        # Step 2: Unambiguous 'ё' restoration on Cyrillic words.
        if self._morph is not None:
            for i, tok in enumerate(out_tokens):
                if _CYR_WORD_RE.match(tok) and ("е" in tok.lower()) and ("ё" not in tok.lower()):
                    out_tokens[i] = self._restore_unambiguous_yo(tok)

        result = "".join(out_tokens)
        return re.sub(r"\s{2,}", " ", result).strip()

    def _find_prev_word(self, tokens: List[str], index: int) -> Optional[str]:
        j = index - 1
        while j >= 0:
            t = tokens[j]
            if t.isspace():
                j -= 1
                continue
            if _CYR_WORD_RE.match(t.replace("-", "")):
                return t.lower()
            return None
        return None

    def _find_head_noun_after(self, tokens: List[str], index: int) -> Optional[str]:
        """Look ahead past up to 2 adjectives to find the governed noun after a numeral."""
        if self._morph is None:
            return None

        j = index + 1
        skipped_words = 0
        while j < len(tokens) and skipped_words < 3:
            t = tokens[j]
            if t.isspace():
                j += 1
                continue
            if not _CYR_WORD_RE.match(t):
                return None

            parses = self._morph.parse(t)
            if not parses:
                return None

            # Prefer noun parse if present among high-scoring parses
            for p in parses[:4]:
                if p.tag.POS == "NOUN":
                    return t
            if any(p.tag.POS in ("ADJF", "PRTF", "NPRO") for p in parses[:3]):
                skipped_words += 1
                j += 1
                continue
            return None

        return None

    def _infer_gender_and_case(
        self,
        num_val: int,
        prev_word: Optional[str],
        noun_word: Optional[str],
    ) -> Tuple[str, str]:
        if self._morph is None or not noun_word:
            return ("masc", "nomn")

        parses = [p for p in self._morph.parse(noun_word) if p.tag.POS == "NOUN"]
        if not parses:
            return ("masc", "nomn")

        best_gender = parses[0].tag.gender or "masc"
        allowed_cases = _PREPOSITION_CASES.get(prev_word or "")

        # 1. If preceded by a preposition, match noun's grammatical case with the preposition's case.
        if allowed_cases:
            for p in parses:
                if p.tag.case in allowed_cases:
                    g = p.tag.gender or best_gender
                    # For "в/на/за 2 секунды" (accusative) keep nomn/accs form ("две"), not gent ("двух")!
                    if p.tag.case == "accs":
                        return (g, "nomn")
                    return (g, p.tag.case)

        # 2. Without a governing preposition, check whether the noun is in an oblique case (e.g. "лопатами" = ablt).
        mod100 = abs(num_val) % 100
        mod10 = abs(num_val) % 10

        # In Russian, nominative/accusative numerals 2,3,4 govern genitive singular ("2 лопаты", "2 врага"),
        # and 5..20 govern genitive plural ("5 лопат", "5 врагов").
        if mod10 == 1 and mod100 != 11:
            # "1 лопата" (nomn), "1 лопату" (accs), "1 лопаты" (gent), "1 лопатой" (ablt)
            top_case = parses[0].tag.case or "nomn"
            for p in parses:
                if p.tag.number == "sing" and p.tag.case in ("nomn", "accs", "gent", "datv", "ablt", "loct"):
                    return (p.tag.gender or best_gender, p.tag.case)
            return (best_gender, top_case)

        if 2 <= mod10 <= 4 and not (12 <= mod100 <= 14):
            # If the noun can be genitive singular ("лопаты", "врага", "башни", "окна"),
            # the numeral phrase itself is nominative/accusative ("две лопаты", "два врага").
            for p in parses:
                if p.tag.case == "gent" and p.tag.number == "sing":
                    return (p.tag.gender or best_gender, "nomn")
            for p in parses:
                if p.tag.case in ("nomn", "accs") and p.tag.number == "plur":
                    return (p.tag.gender or best_gender, "nomn")
            # Otherwise check plural oblique cases ("лопатами" -> ablt -> "двумя", "лопатам" -> datv -> "двум")
            for p in parses:
                if p.tag.number == "plur" and p.tag.case in ("ablt", "datv", "loct", "gent"):
                    return (p.tag.gender or best_gender, p.tag.case)
            return (best_gender, "nomn")

        # 5, 6, ..., 0
        for p in parses:
            if p.tag.case == "gent" and p.tag.number == "plur":
                return (p.tag.gender or best_gender, "nomn")
        for p in parses:
            if p.tag.number == "plur" and p.tag.case in ("ablt", "datv", "loct"):
                return (p.tag.gender or best_gender, p.tag.case)

        return (best_gender, "nomn")

    def _inflect_numeral_words(self, words: List[str], gender: str, target_case: str) -> str:
        if self._morph is None or target_case == "nomn":
            return " ".join(words)

        inflected: List[str] = []
        for w in words:
            if w == "минус":
                inflected.append(w)
                continue

            parses = self._morph.parse(w)
            chosen: Optional[str] = None
            grammemes = {target_case}
            if w in ("один", "одна", "одно", "два", "две") and gender in ("masc", "femn", "neut"):
                grammemes.add(gender)

            for p in parses:
                if p.tag.POS in ("NUMR", "ADJF", "NOUN"):
                    res = p.inflect(grammemes) or p.inflect({target_case})
                    if res is not None:
                        chosen = res.word
                        break

            inflected.append(chosen or w)

        return " ".join(inflected)

    def _convert_number_in_context(self, tokens: List[str], index: int) -> str:
        token = tokens[index]
        sep_idx = token.find(".")
        if sep_idx < 0:
            sep_idx = token.find(",")

        if sep_idx >= 0:
            int_part = token[:sep_idx]
            frac_part = token[sep_idx + 1 :]
            neg = int_part.startswith("-")
            if neg:
                int_part = int_part[1:]
            try:
                int_words = " ".join(integer_to_russian_words(int(int_part), "masc"))
            except ValueError:
                int_words = int_part
            try:
                if frac_part.startswith("0") and len(frac_part) > 1:
                    frac_words = " ".join(
                        _UNITS_MASC[int(ch)] if ch != "0" else "ноль" for ch in frac_part
                    )
                else:
                    frac_words = " ".join(integer_to_russian_words(int(frac_part), "masc"))
            except ValueError:
                frac_words = frac_part
            prefix = "минус " if neg else ""
            return f"{prefix}{int_words} и {frac_words}"

        try:
            num_val = int(token)
        except ValueError:
            return token

        prev_word = self._find_prev_word(tokens, index)
        noun_word = self._find_head_noun_after(tokens, index)
        gender, target_case = self._infer_gender_and_case(num_val, prev_word, noun_word)

        # For accusative singular feminine ("вижу 1 лопату" -> "вижу одну лопату"),
        # pass target_case="accs" only for 1; for 2..4 keep nomn ("две") unless oblique.
        words = integer_to_russian_words(num_val, gender=gender)
        return self._inflect_numeral_words(words, gender=gender, target_case=target_case)

    def _restore_unambiguous_yo(self, word: str) -> str:
        lower = word.lower()
        cached = self._yo_cache.get(lower)
        if cached is not None:
            return _match_case(word, cached)

        if self._morph is None:
            return word

        parses = self._morph.parse(lower)
        known_forms = set()
        for p in parses:
            if not p.is_known:
                continue
            if p.word.replace("ё", "е") == lower:
                known_forms.add(p.word)

        if len(known_forms) == 1:
            only = next(iter(known_forms))
            resolved = only if "ё" in only else lower
        else:
            # Ambiguous homograph (e.g. "все" vs "всё", "небо" vs "нёбо") or unknown word -> leave untouched.
            resolved = lower

        if len(self._yo_cache) > 8192:
            self._yo_cache.clear()
        self._yo_cache[lower] = resolved
        return _match_case(word, resolved)


def _match_case(template: str, replacement: str) -> str:
    if template.isupper():
        return replacement.upper()
    if template[:1].isupper():
        return replacement[:1].upper() + replacement[1:]
    return replacement
