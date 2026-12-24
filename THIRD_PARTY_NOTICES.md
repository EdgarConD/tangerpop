# Third-party notices

The source code of Tangerpop is licensed under the GNU General Public License, version 3
([`LICENSE`](LICENSE)). The data, models and libraries listed here are separate works. Each one keeps its
own license, and the GPL does not replace it.

License texts are in [`licenses`](licenses), except the Arphic Public License, which is next to its data.

| Component | Used for | License | Included |
|---|---|---|---|
| CC-CEDICT | Definitions in English | CC BY-SA 4.0 | Yes |
| wordfreq | Word frequency | CC BY-SA 4.0 (data) | Yes |
| hsk30 | HSK 3.0 levels | CC BY 4.0 | Yes |
| Tatoeba | Example sentences | CC BY 2.0 FR | Yes |
| Make Me a Hanzi | Stroke order | Arphic Public License | Yes |
| PP-OCRv6 small and tiny, PP-LCNet | Text recognition models | Apache-2.0 | Yes |
| Sdcb.SimdPaddleOCR | Text recognition | Apache-2.0 | Yes |
| SQLite, SQLitePCLRaw | Local database | Public domain, Apache-2.0 | Yes |
| Microsoft.Data.Sqlite | Local database | MIT | Yes |
| C#/WinRT | Access to the Windows OCR | MIT | Yes |
| .NET and Windows Desktop runtimes | Running the application | MIT and Microsoft licenses | Only in the installer |
| HanDeDict, CFDICT, CC-CIDICT, CVDICT | Definitions in other languages | CC BY-SA | No, optional downloads |

## Data

### CC-CEDICT

Chinese-English dictionary maintained by its community and published by MDBG.
Based on CEDICT, Copyright (C) 1997, 1998 Paul Andrew Denisowski.

- Project: <https://cc-cedict.org/>
- License: [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/)
- File: `Data/cedict_ts.u8`, the release of 26 August 2026, unmodified. On its first start, Tangerpop
  converts it to a SQLite database on the user's computer. The entries keep their license.

### wordfreq

The word ranks come from the Chinese list of wordfreq 3.1.1, by **Robyn Speer**.

- Project: <https://github.com/rspeer/wordfreq>
- License of the data: [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/)
- File: `Data/word_frequency.tsv`. Changes: only the 60,000 most frequent words written in Han characters
  were kept, with their rank instead of their frequency. The file has the same license.

wordfreq combines several sources that ask for credit:

- SUBTLEX word lists, by Marc Brysbaert et al., which are freely available data:
  <http://crr.ugent.be/programs-data/subtitle-frequencies>. For Chinese: Cai, Q., & Brysbaert, M. (2010).
  SUBTLEX-CH: Chinese word and character frequencies based on film subtitles. PLoS ONE, 5(6), e10729.
- OPUS OpenSubtitles 2018, <http://opus.nlpl.eu/OpenSubtitles.php>, from
  <http://www.opensubtitles.org/>.
- Google Books Ngrams, <http://books.google.com/ngrams>.
- The Leeds Internet Corpus, University of Leeds Centre for Translation Studies,
  <http://corpus.leeds.ac.uk/list.html>.
- Wikipedia, <http://www.wikipedia.org>, and ParaCrawl, <https://paracrawl.eu>.

The frequency categories that Tangerpop shows are approximate and are not part of HSK.

### HSK 3.0 levels

Levels of 10,940 words in the 2026 HSK 3.0 syllabus, from the structured data of `profesorm/hsk30`.

- Data: <https://github.com/profesorm/hsk30>
- License: [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)
- File: `Data/hsk_levels.tsv`. Changes: only the words and their lowest level were kept.
- Original syllabus: Chinese Testing International, <https://www.chinesetest.cn/syllabus>. The authors of
  `hsk30` do not claim ownership of it.

Tangerpop is not affiliated with or endorsed by Chinese Testing International. HSK is a trademark of its owner.

### Tatoeba

Example sentences and their translations, written by the volunteers of Tatoeba.

- Project: <https://tatoeba.org/>
- License: [CC BY 2.0 FR](https://creativecommons.org/licenses/by/2.0/fr/)
- File: `Data/example_sentences.tsv.gz`, a selection from the exports of 19 December 2026: up to three
  sentences per word for each language. Changes: repeated spaces were removed from the text.

Every row keeps the number and the author of the sentence and of its translations, and the pop-up shows the
authors. Any sentence can be seen at `https://tatoeba.org/sentences/show/<number>`.

### Make Me a Hanzi

Stroke order of more than 9,000 characters, derived from the fonts AR PL KaitiM GB and AR PL UKai.
Copyright (C) 1999 Arphic Technology Co., Ltd.

- Project: <https://github.com/skishore/makemeahanzi>
- License: Arphic Public License, in [`Data/ARPHIC_PUBLIC_LICENSE.txt`](Data/ARPHIC_PUBLIC_LICENSE.txt)
- File: `Data/stroke_graphics.jsonl.gz`, which is `graphics.txt` compressed, without changes.

Its license is not compatible with the GPL. It is distributed next to the program as an independent data
file that the program reads, and must be kept separate.

## Optional dictionaries

Tangerpop does not include these dictionaries. It downloads them from their authors when the user chooses them
and converts them to a SQLite database on the user's computer. The entries keep their license.

- **HanDeDict** (German), published by Gábor L Ugray. Created with the support of the Chinesisch-Deutsche
  Gesellschaft e.V. Hamburg, under the direction of Dr. Michael Klaus Engel and Jan Hefti:
  <https://handedict.zydeo.net/>. [CC BY-SA 3.0](https://creativecommons.org/licenses/by-sa/3.0/).
  Tangerpop leaves out the examples ("Bsp.:") that follow the definitions.
- **CFDICT** (French), by Chine Informations: <https://chine.in/mandarin/open/CFDICT/>.
  [CC BY-SA 3.0](https://creativecommons.org/licenses/by-sa/3.0/).
- **CC-CIDICT** (Indonesian), translated from CC-CEDICT by Harmony Mandarin: <https://cidict.org/>.
  [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/).
- **CVDICT** (Vietnamese), translated from CC-CEDICT by Phong Phan: <https://github.com/ph0ngp/CVDICT>.
  [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/).

## Text recognition

### PaddleOCR models

The PP-OCRv6 small and tiny detection and recognition models and the PP-LCNet text line orientation model.
Copyright (c) PaddlePaddle Authors. All Rights Reserved.

- Project: <https://github.com/PaddlePaddle/PaddleOCR>
- License: Apache License 2.0, in [`licenses/Apache-2.0.txt`](licenses/Apache-2.0.txt)

### Sdcb.SimdPaddleOCR

The packages Sdcb.SimdPaddleOCR 3.0.0, ModelProvider, Models.ChineseV6Small and Models.TextLineOrientation 1.0.0, and Models.ChineseV6Tiny 1.0.1,
by sdcb. They include C# ports of parts of PaddleX and OpenCV, both under the Apache License 2.0.

- Project: <https://github.com/sdcb/SimdPaddleOCR>
- License: Apache License 2.0, in [`licenses/Apache-2.0.txt`](licenses/Apache-2.0.txt)

PaddleOCR and PP-OCR are trademarks of their owners, who do not endorse Tangerpop.

## Libraries

- **Microsoft.Data.Sqlite** 10.0.11. Copyright (c) .NET Foundation and Contributors.
  MIT License, in [`licenses/dotnet-MIT.txt`](licenses/dotnet-MIT.txt). <https://github.com/dotnet/dotnet>
- **SQLitePCLRaw** 2.1.12. Copyright 2014-2024 SourceGear, LLC.
  Apache License 2.0, in [`licenses/Apache-2.0.txt`](licenses/Apache-2.0.txt).
  <https://github.com/ericsink/SQLitePCL.raw>
- **SQLite**, inside SQLitePCLRaw. Public domain. <https://sqlite.org/copyright.html>
- **C#/WinRT** 2.3.1. Copyright (c) Microsoft Corporation.
  MIT License, in [`licenses/CsWinRT-MIT.txt`](licenses/CsWinRT-MIT.txt).
  <https://github.com/microsoft/CsWinRT>

## .NET, in the installer

The installer includes the .NET 10 and Windows Desktop runtimes, so that nothing else has to be installed.
Copyright (c) .NET Foundation and Contributors.

- Project: <https://github.com/dotnet/dotnet>
- License: MIT, in [`licenses/dotnet-MIT.txt`](licenses/dotnet-MIT.txt). The notices of the software they
  contain are in [`licenses/dotnet-third-party-notices.txt`](licenses/dotnet-third-party-notices.txt).
- Some of the Windows files of the runtimes are not under the MIT License: `coreclr.dll`,
  `Microsoft.DiaSymReader.Native.amd64.dll`, `PresentationNative_cor3.dll`, `vcruntime140_cor3.dll` and
  `wpfgfx_cor3.dll` use the .NET Library License, and `D3DCompiler_47_cor3.dll` uses the Windows SDK License. See
  <https://github.com/dotnet/core/blob/main/license-information-windows.md>.

The installer is made with [Inno Setup](https://jrsoftware.org/isinfo.php), by Jordan Russell and Martijn Laan.
