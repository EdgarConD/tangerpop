"""Generate the compact learning datasets bundled with ChineseView.

Sources:
- HSK 3.0 2026 vocabulary CSV by profesorm, derived from the official CTI API.
- wordfreq 3.1.1 Chinese frequency data.
"""

from __future__ import annotations

import argparse
import csv
import pathlib
import sys


LEVEL_PREFIXES = {
    "一级": 1,
    "二级": 2,
    "三级": 3,
    "四级": 4,
    "五级": 5,
    "六级": 6,
    "七-九级": 7,
}


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser()
    parser.add_argument("--hsk-csv", required=True, type=pathlib.Path)
    parser.add_argument("--wordfreq-path", required=True, type=pathlib.Path)
    parser.add_argument("--output-dir", required=True, type=pathlib.Path)
    return parser.parse_args()


def write_hsk(source: pathlib.Path, target: pathlib.Path) -> int:
    levels: dict[str, int] = {}
    with source.open("r", encoding="utf-8-sig", newline="") as stream:
        for row in csv.DictReader(stream):
            word = row.get("word", "").strip()
            level_name = row.get("levelName", "").strip()
            level = next(
                (value for prefix, value in LEVEL_PREFIXES.items() if level_name.startswith(prefix)),
                None,
            )
            if word and level is not None:
                levels[word] = min(levels.get(word, level), level)

    with target.open("w", encoding="utf-8", newline="\n") as stream:
        stream.write("word\tlevel\n")
        for word, level in levels.items():
            stream.write(f"{word}\t{level}\n")
    return len(levels)


def is_hanzi_word(word: str) -> bool:
    return bool(word) and all(
        "\u3400" <= character <= "\u9fff" or character == "〇"
        for character in word
    )


def write_frequency(wordfreq_path: pathlib.Path, target: pathlib.Path) -> int:
    sys.path.insert(0, str(wordfreq_path))
    from wordfreq import top_n_list

    candidates = top_n_list("zh", 100_000, wordlist="best")
    words = [word for word in candidates if is_hanzi_word(word)][:60_000]

    with target.open("w", encoding="utf-8", newline="\n") as stream:
        stream.write("word\trank\n")
        for rank, word in enumerate(words, start=1):
            stream.write(f"{word}\t{rank}\n")
    return len(words)


def main() -> None:
    args = parse_args()
    args.output_dir.mkdir(parents=True, exist_ok=True)
    hsk_count = write_hsk(args.hsk_csv, args.output_dir / "hsk_levels.tsv")
    frequency_count = write_frequency(
        args.wordfreq_path,
        args.output_dir / "word_frequency.tsv",
    )
    print(f"HSK entries: {hsk_count}")
    print(f"Frequency entries: {frequency_count}")


if __name__ == "__main__":
    main()
