# Contributing

Thank you for helping. You can write in English or Spanish.

## Without code

- **Report a problem or suggest an idea** in [Issues](https://github.com/EdgarConD/tangerpop/issues/new/choose).
  For a word that is read or divided wrongly, include the whole sentence. Issues are public: hide anything private in your
  screenshots.
- **Review a translation.** English, Vietnamese, Thai and Korean need a native speaker. The texts are in
  [`Languages`](Languages).
- **Correct a definition** in the dictionary itself, so that everyone gets it: English in
  [CC-CEDICT](https://cc-cedict.org/), and example sentences in [Tatoeba](https://tatoeba.org/).

A security problem should not go in a public issue. Use **Security → Report a vulnerability** in the repository.

## Build it

You need Windows 10 (version 2004 or later) or 11, 64-bit, and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet run --project ChineseView.csproj
```

Or open `ChineseView.slnx` in Visual Studio 2026. The project, its folders and its files keep the original name,
ChineseView.

Exit Tangerpop from its tray icon before you build, or its files will be in use. A copy that you build uses the same words
and settings as the installed one.

| Folder | Contents |
|---|---|
| `Platform`, `Services` | Windows, screen capture, text recognition and voice |
| `Language`, `Dictionary` | Word division, pinyin and dictionaries |
| `Vocabulary` | History, saved words and Anki |
| `Presentation`, `Localization` | Windows, pop-up and interface languages |
| `Data`, `tools` | Learning data, and the scripts that generate it |
| `Tests` | Functional tests |

## Test it

```powershell
dotnet run --project Tests/ChineseView.FunctionalTests.csproj -- --ui --ocr
```

| Option | What it adds |
|---|---|
| `--ui` | The pop-up and the windows |
| `--ocr` | Text recognition on synthetic images |
| `--screen`, `--live`, `--input` | A real window on your screen. They need `--ui`, and you should not touch the computer meanwhile |
| `--download` | The links of the optional dictionaries (about 30 MB) |
| `--render <folder>` | Saves pictures of the interface |

## Send a change

1. For anything big, open an issue first, so that you do not work in vain.
2. Keep each pull request to one subject, and add a check in `Tests` when the behavior changes.
3. Run the tests above and say what you tried by hand.

Tangerpop tries to be simple and to stay out of the way: a new option needs a good reason. Everything has to keep working
without the internet, and what people read must never leave their computer.

### Add an interface language

1. Copy `Languages/en.json` with the code of the language, such as `fr.json` or `pt-BR.json`.
2. Write its name in `language.name` and translate the other values. Keep the keys and the marks: `{0}` is replaced by a
   value, `{app}` by the name of the application, and `{Analyze}` and similar ones by the keys of that shortcut.
3. Run the tests, which say if a text or a mark is missing.

No code has to change.

### Add a dictionary or other data

A dictionary in CEDICT format only needs an entry in `Data/dictionaries.json`. Data, models and libraries must
have a license that lets everyone redistribute them. Add it, with its authors, to
[`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).

## Build the installer

`installer/build.ps1` creates `publish/Tangerpop-<version>-setup.exe`. The version is in `ChineseView.csproj`.
With `-Store`, it creates the package of the Microsoft Store, `publish/Tangerpop-<version>.msix`.

## License

By contributing, you agree that your code is distributed under the [GPL-3.0](LICENSE), like the rest of the
program. You keep your copyright.
