# Privacy

Tangerpop works on your computer. It has no accounts, no ads, no analytics and no server of its own, and
its author receives nothing about you or about what you read.

## What it reads

- **Text under the cursor**, when you look up a word, or when the cursor stops if you turn that on.
- **The screen**, to find Chinese text in images and paused videos. By default, Tangerpop looks at the monitor where the
  cursor is while the screen is still, and marks the Chinese text. You can turn this off in **Settings → Lookup** or in
  the tray menu, pause Tangerpop, or exclude applications.
- **A few keys while the pop-up is open**, since version 0.9.3. `Esc`, `1`, `2` and `3` act on it for up to 15 seconds.
  Meanwhile, Tangerpop checks whether you start to type, only to give those keys back to your application. It does not
  keep or send what you type. You can turn this off in **Settings → Shortcuts**.

Screen captures stay in memory. They are not saved to a file or sent anywhere, and the text recognition runs on
your computer.

## What it keeps

Everything is in `%LocalAppData%\ChineseView`, on your computer. If you only use the copy from the Microsoft Store, Windows
keeps that folder in a private place of the application instead. If you already had the copy from GitHub, both share the
usual folder:

| File | Contents |
|---|---|
| `words.sqlite3` | The words you looked up or saved, when, how often, your decks and **the sentence where each word was** |
| `settings.json` | Your settings, with your HSK level and the names of the applications you excluded |
| `dictionary.sqlite3`, `dictionaries` | The dictionaries |

If you choose **Start with Windows**, Tangerpop also writes its path in the list of programs that Windows starts.

The history is on from the start. You can pause it or delete it in the `⋯` menu of **Words**, which was
**My words** before version 0.9.4. The files are not encrypted, so anyone with access to your Windows account can open them.

When you uninstall the copy from GitHub, it asks whether to delete this folder too. Uninstalling the copy from the Microsoft
Store deletes its private folder **without asking**, so send the words that you want to keep to Anki first. It does not delete
the usual folder.

## When it uses the internet

- **Optional dictionaries**, only the ones you choose to download. They come from the sites of their authors:
  `raw.githubusercontent.com` (German and Vietnamese), `chine.in` (French) and `cidict.org` (Indonesian). Like
  any website, they can see your IP address.
- **Send feedback** and **Support the project** open GitHub and Ko-fi in your browser. Tangerpop adds
  nothing to them, and their own privacy policies apply.
- **Add a voice** opens the settings of Windows, which download the voice from Microsoft if you add one.

It does not look for updates. The Microsoft Store updates its own copy.

## Anki

When you send words to Anki, Tangerpop gives them to the Anki on your computer, through a temporary file and, if you have
it, the AnkiConnect add-on at `127.0.0.1`. Without the add-on, that file stays in a temporary folder until it
is cleaned, because Anki reads it later. Anki may then sync the words with your AnkiWeb account, if you use one.

## Changes

If a new version changes any of this, its release notes will say so, and the
[history of this file](https://github.com/EdgarConD/tangerpop/commits/main/PRIVACY.md) shows every change.
Questions: [open an issue](https://github.com/EdgarConD/tangerpop/issues/new/choose).
