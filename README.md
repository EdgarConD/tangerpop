<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/logo-dark.svg">
    <img src="docs/images/logo-light.svg" alt="Tangerpop" width="360">
  </picture>
</p>

<p align="center">
  <strong>Point at a Chinese word anywhere on your screen and see what it means.</strong><br>
  A free tool for Mandarin learners, for Windows.
</p>

<p align="center">
  <strong><a href="https://apps.microsoft.com/detail/9nfwp971n70h">Get it from the Microsoft Store</a></strong> ·
  <a href="https://github.com/EdgarConD/tangerpop/releases">Installer</a> ·
  <a href="PRIVACY.md">Privacy</a> ·
  <a href="CONTRIBUTING.md">Contribute</a> ·
  <a href="README.es.md">Español</a>
</p>

Tangerpop reads the word under your cursor in web pages, documents, images, paused videos and games, and shows its
pinyin and meaning next to it. Everything runs on your computer.

https://github.com/user-attachments/assets/3ea63c82-d1cd-4c3c-862f-0a6e866831be

> **This is a beta.** It works, but few people have tried it yet. If something fails, please
> [tell us](https://github.com/EdgarConD/tangerpop/issues/new/choose).

<p align="center"><img src="docs/images/popup.png" alt="The pop-up of 女朋友, with its pinyin, its meaning, example sentences and the meaning of each character" width="440"></p>

**[Watch the demo](https://www.youtube.com/watch?v=8ayfr53Fm74)** · **[YouTube channel](https://www.youtube.com/@EdgarConD-Dev)**

## Features

- **Works in any application.** If a program does not share its text, Tangerpop reads it from the screen.
- **Finds whole words.** It divides the sentence by how common each word is, and you can correct the choice.
- **Marks Chinese on the screen**, also inside images. Hold `Ctrl` and drag to select it.
- **More than a definition:** HSK 3.0 level, frequency, example sentences, stroke order and pronunciation.
- **Remembers your words** with the sentence where you found them. Save them in decks and send them to Anki.
- **Your way:** simplified or traditional, fonts, colors by tone or level, themes and shortcuts.
- **Private.** No accounts and no tracking. It only uses the internet to download the dictionaries you choose.

<p align="center"><img src="docs/images/home.jpg" alt="The first section, with the search, the saved words, the new words of the last seven days and the main switches" width="80%"></p>

<p align="center">
  <img src="docs/images/words.png" alt="The words, with the level, the number of lookups and the sentence of each word" width="49%">
  <img src="docs/images/settings.png" alt="The appearance settings, with a preview of the pop-up" width="49%">
</p>

## Install

You need Windows 11, or Windows 10 version 2004 or later, 64-bit.

**[Get it from the Microsoft Store](https://apps.microsoft.com/detail/9nfwp971n70h).** This is the easiest way:
Windows shows no warning and keeps it up to date. Then follow the welcome guide, point at a Chinese word and press
`Ctrl + Shift + D`.

**Or use the installer**, which gets each new version first:

1. Download `Tangerpop-<version>-setup.exe` from [Releases](https://github.com/EdgarConD/tangerpop/releases) and
   open it. It takes about 100 MB to download, includes everything it needs and does not ask for administrator rights.
2. The installer is not digitally signed yet, so Windows may show a warning. If you downloaded it from this page,
   choose **More info → Run anyway**.

You only need one of the two. If you change from the installer to the Store, keep your words when the uninstaller asks,
and the copy from the Store will use them.

To hear the words you need a Chinese voice. If you have none, **Settings → Audio** opens the page of Windows that adds it.

## Shortcuts

| Shortcut | Action |
|---|---|
| `Ctrl + Shift + D` | Look up the word under the cursor, or close the pop-up |
| `Ctrl + Shift + O` | Choose text in an image |
| `Ctrl + Shift + E` | Search for a word |
| `Ctrl + Shift + A` | Hear the last word |
| `Ctrl + Shift + S` | Settings |
| `Ctrl + Shift + Q` | Exit |

You can change them in **Settings → Shortcuts**. Closing the window does not exit Tangerpop: it stays next to the clock,
and a click on its icon opens the window again.

## Using it

**The pop-up.** At the top right you can hear the word, see examples and save it with the star. `⋯` opens the characters,
the stroke order, and **Other actions…**, where **Adjust** chooses another word of the same text. While it is open, `Esc`
closes it, `1` listens, `2` saves the word and `3` shows the examples. `Ctrl + Shift + D` on an English word
finds Chinese words with that meaning.

**Search.** `Ctrl + Shift + E` finds words that are not on the screen. Write characters, pinyin with or without tones
(`pengyou`, `peng2 you`, `péngyou`) or English, or paste a whole sentence.

**Without shortcuts.** In **Settings → Lookup**, turn on **Look up when the cursor stops**. You can mark only your saved
words, or also the ones above your HSK level. **Game mode** hides the marks
and the automatic lookups while an application fills the screen, and you can exclude applications.

**Anki.** In **Words**, choose the words and press **Send to Anki**. With the
[AnkiConnect](https://ankiweb.net/shared/info/2055492159) add-on they are added without asking. Without Anki on your
computer, **Export** creates an `.apkg` for another computer or a phone. Your own decks arrive as subdecks.

## Languages

The interface is in English, Spanish, Vietnamese, Thai and Korean. The definitions are in English, from CC-CEDICT, and
you can download others:

| Language | Dictionary | Words | Download | On disk |
|---|---|---|---|---|
| German | HanDeDict | 161,371 | 11 MB | 21 MB |
| French | CFDICT | 56,296 | 4 MB | 6 MB |
| Indonesian | CC-CIDICT | 125,683 | 10 MB | 16 MB |
| Vietnamese | CVDICT, mostly translated with AI | 122,597 | 4 MB | 20 MB |

There is no free and current dictionary in Spanish, Thai or Korean that we know of. If you know one,
[tell us](https://github.com/EdgarConD/tangerpop/issues/new/choose).

## Limits

- Text recognition can fail with handwriting, very small text, decorative fonts or busy backgrounds. The pop-up says when
  the reading is doubtful.
- In images, the mark over a word can be slightly off.
- Words are divided by frequency, not by the sense of the sentence, so ambiguous ones such as `乒乓球拍卖完了` can
  be divided wrongly.
- Games in exclusive full screen and video protected with DRM can be captured as a black screen.

## Build it

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download). Then run `dotnet run --project ChineseView.csproj`.
[`CONTRIBUTING.md`](CONTRIBUTING.md) explains the tests, the translations and the installer. The code keeps the original
name of the project, ChineseView.

## Support

Tangerpop is free. If it helps you, you can [support it on Ko-fi](https://ko-fi.com/edgarcond), report a problem or tell
a friend who is learning Chinese.

## License

Copyright (C) 2026 EdgarConD. The code is under the [GPL-3.0](LICENSE), with no warranty. The dictionaries, data, models
and libraries keep their own licenses, which are in [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md). Thank you to
CC-CEDICT, Tatoeba, wordfreq, Make Me a Hanzi, PaddleOCR and everyone else listed there.
