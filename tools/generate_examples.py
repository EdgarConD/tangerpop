"""Generate the example sentences bundled with ChineseView from the Tatoeba exports.

Download these files into one folder and decompress them:
- https://downloads.tatoeba.org/exports/per_language/cmn/cmn_sentences_detailed.tsv.bz2
- https://downloads.tatoeba.org/exports/per_language/cmn/cmn-eng_links.tsv.bz2
- https://downloads.tatoeba.org/exports/per_language/cmn/cmn-spa_links.tsv.bz2
- https://downloads.tatoeba.org/exports/per_language/eng/eng_sentences_detailed.tsv.bz2
- https://downloads.tatoeba.org/exports/per_language/spa/spa_sentences_detailed.tsv.bz2
- https://downloads.tatoeba.org/exports/user_languages.tar.bz2

Every sentence keeps its number and its author, as its CC BY 2.0 FR license requires.
"""

from __future__ import annotations

import argparse
import collections
import gzip
import math
import pathlib
import re

SENTENCES_PER_WORD = 3
SHORTEST = 4
LONGEST = 25
BEST_LENGTH = 12
LONGEST_WORD = 8
UNKNOWN = ("", "\\N")
HAN = re.compile("[\u3400-\u9fff]+")

Sentence = collections.namedtuple("Sentence", "number text author")


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser()
    parser.add_argument("--tatoeba-dir", required=True, type=pathlib.Path)
    parser.add_argument("--data-dir", required=True, type=pathlib.Path)
    return parser.parse_args()


def read_sentences(path: pathlib.Path, wanted: set[str] | None = None) -> dict[str, Sentence]:
    result = {}
    with path.open(encoding="utf-8", newline="\n") as stream:
        for line in stream:
            number, _, text, author, *_ = line.rstrip("\n").split("\t")
            if (wanted is None or number in wanted) and author not in UNKNOWN:
                result[number] = Sentence(number, " ".join(text.split()), author)
    return result


def read_links(path: pathlib.Path) -> dict[str, list[str]]:
    links = collections.defaultdict(list)
    with path.open(encoding="utf-8") as stream:
        for line in stream:
            source, target = line.split()
            links[source].append(target)
    return links


def read_native_authors(path: pathlib.Path) -> set[str]:
    with path.open(encoding="utf-8") as stream:
        rows = (line.split("\t") for line in stream)
        return {row[2] for row in rows if row[0] == "cmn" and row[1] == "5"}


class Segmenter:
    """Splits sentences into dictionary words, preferring the frequent ones."""

    def __init__(self, data_dir: pathlib.Path) -> None:
        self.simplified: dict[str, str] = {}
        self.vulgar: set[str] = set()
        traditional_only: set[str] = set()
        with (data_dir / "cedict_ts.u8").open(encoding="utf-8") as stream:
            for line in stream:
                if line.startswith("#"):
                    continue
                traditional, simplified, rest = line.split(" ", 2)
                self.simplified[simplified] = simplified
                self.simplified.setdefault(traditional, simplified)
                if len(traditional) == 1 and traditional != simplified:
                    traditional_only.add(traditional)
                if "(vulgar)" in rest:
                    self.vulgar.update((traditional, simplified))
        self.traditional_only = {c for c in traditional_only if self.simplified[c] != c}
        with (data_dir / "word_frequency.tsv").open(encoding="utf-8") as stream:
            next(stream)
            self.ranks = {word: int(rank) for word, rank in (line.split("\t") for line in stream)}

    def _cost(self, word: str) -> float:
        rank = self.ranks.get(self.simplified.get(word, word)) or self.ranks.get(word)
        if rank:
            return math.log(rank + 10) + 1
        return 13.5 if len(word) > 1 else 15.5

    def split(self, text: str) -> dict[str, int]:
        """Returns the words of a sentence and where each one appears first."""
        words: dict[str, int] = {}
        for match in HAN.finditer(text):
            run = match.group()
            best = [0.0] + [math.inf] * len(run)
            start = [0] * (len(run) + 1)
            for i in range(len(run)):
                for end in range(i + 1, min(i + LONGEST_WORD, len(run)) + 1):
                    word = run[i:end]
                    if end - i > 1 and word not in self.simplified:
                        continue
                    cost = best[i] + self._cost(word)
                    if cost < best[end]:
                        best[end], start[end] = cost, i
            end = len(run)
            while end:
                word = run[start[end]:end]
                end = start[end]
                position = match.start() + end
                words[word] = min(words.get(word, position), position)
        return words


def main() -> None:
    args = parse_args()
    source = args.tatoeba_dir
    segmenter = Segmenter(args.data_dir)
    natives = read_native_authors(source / "user_languages.csv")
    chinese = read_sentences(source / "cmn_sentences_detailed.tsv")
    translations = {}
    for language in ("spa", "eng"):
        links = read_links(source / f"cmn-{language}_links.tsv")
        known = read_sentences(
            source / f"{language}_sentences_detailed.tsv", {n for targets in links.values() for n in targets})
        translations[language] = {
            number: min((known[n] for n in targets if n in known), key=lambda s: (len(s.text), int(s.number)))
            for number, targets in links.items()
            if any(n in known for n in targets)
        }
    spanish, english = translations["spa"], translations["eng"]

    candidates = collections.defaultdict(list)
    starts: dict[tuple[str, str], int] = {}
    seen = set()
    for sentence in sorted(chinese.values(), key=lambda s: int(s.number)):
        length = sum(map(len, HAN.findall(sentence.text)))
        if not SHORTEST <= length <= LONGEST or sentence.text in seen or max(sentence.text) > "\uffff":
            continue
        if sentence.number not in spanish and sentence.number not in english:
            continue
        words = segmenter.split(sentence.text)
        if words.keys() & segmenter.vulgar:
            continue
        seen.add(sentence.text)
        native = sentence.author in natives
        rank = (
            not native,
            any(character in segmenter.traditional_only for character in sentence.text),
            abs(length - BEST_LENGTH),
            int(sentence.number),
        )
        for word in {segmenter.simplified[word] for word in words if word in segmenter.simplified}:
            candidates[word].append((rank, sentence.number))
            starts[word, sentence.number] = min(
                start for form, start in words.items() if segmenter.simplified.get(form) == word)

    # Each language has its own choice, so no word lacks examples that exist in English.
    chosen = collections.defaultdict(list)
    for word, sentences in candidates.items():
        best = [number for _, number in sorted(sentences)]
        in_english = [number for number in best if number in english][:SENTENCES_PER_WORD]
        in_spanish = [number for number in best if number in spanish][:SENTENCES_PER_WORD]
        in_spanish += [n for n in in_english if n not in in_spanish][:SENTENCES_PER_WORD - len(in_spanish)]
        for number in dict.fromkeys(in_spanish + in_english):
            places = (str(picked.index(number)) if number in picked else "" for picked in (in_spanish, in_english))
            chosen[number].append(":".join((word, str(starts[word, number]), *places)))

    # The words end with their place among the examples in Spanish and in English.
    rows = ["number\ttext\tauthor\tspanish number\tspanish\tspanish author"
            "\tenglish number\tenglish\tenglish author\twords"]
    for number in sorted(chosen, key=int):
        fields = [number, chinese[number].text, chinese[number].author]
        for translations_in in (spanish, english):
            fields += translations_in.get(number) or ("", "", "")
        rows.append("\t".join((*fields, ",".join(sorted(chosen[number])))))
    target = args.data_dir / "example_sentences.tsv.gz"
    target.write_bytes(gzip.compress("\n".join(rows).encode("utf-8"), 9, mtime=0))
    in_spanish = sum(any(n in spanish for _, n in s) for s in candidates.values())
    in_english = sum(any(n in english for _, n in s) for s in candidates.values())
    print(f"{len(chosen)} sentences, {len(candidates)} words ({in_spanish} with Spanish, {in_english} with English), "
          f"{sum(chinese[n].author in natives for n in chosen)} by native speakers, {target.stat().st_size} bytes")


if __name__ == "__main__":
    main()
