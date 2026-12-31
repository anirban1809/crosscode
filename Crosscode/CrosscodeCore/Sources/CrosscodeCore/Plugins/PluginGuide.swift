/// What the agent has to know to write a plugin. Each draft gets a copy as PLUGIN_GUIDE.md.
/// The blocks and calls have to match PluginScriptLibrary.
public enum PluginGuide {
    /// Goes before the first message of a session in which the user makes a plugin.
    public static let instructions = """
        You are making a plugin for Crosscode, a Mac app for working with coding agents. \
        The folder that you work in is the folder of the plugin. \
        First read PLUGIN_GUIDE.md in that folder. It has everything that a plugin can do. \
        Then write or change the files of the plugin. Do not change PLUGIN_GUIDE.md. \
        Use your tools for reading and writing files, not commands, because the user has to allow each command. \
        You can't run the plugin yourself, so do not try to test it. The user sees a preview next to this chat, and it loads your \
        files again after each answer. \
        The user may not be a programmer, so tell them in one or two plain sentences what the plugin does now \
        and what to try. Do not show code.
        """

    public static let text = #"""
    # Making a Crosscode plugin

    A plugin is a folder with these files:

    | File | For |
    | --- | --- |
    | `plugin.json` | Every plugin |
    | `README.md` | Every plugin. It tells the user about the plugin |
    | `main.js` | A plugin that shows controls (`"kind": "ui"`) |
    | `instructions.md` | A plugin that starts a conversation (`"kind": "chat"`) |

    Use `"ui"` when the user wants to see, choose or click things.
    Use `"chat"` when the user wants an agent that works in a certain way.

    ## plugin.json

    ```json
    {
      "version": 1,
      "id": "release-notes",
      "name": "Release notes",
      "description": "Turns the commits since a version into release notes",
      "pluginVersion": "1.0.0",
      "author": { "name": "Mira Lang", "email": "mira@example.com", "website": "https://example.com" },
      "homepage": "https://example.com/release-notes",
      "license": "MIT",
      "icon": "doc.text",
      "kind": "ui",
      "opensIn": "page",
      "permissions": {
        "files": true,
        "agent": true,
        "commands": {
          "versions": ["git", "tag", "--sort=-creatordate"],
          "changes": ["git", "log", "--oneline", "{version}..HEAD"]
        }
      }
    }
    ```

    - `id`: small letters, numbers and dashes. The user types `@release-notes` to use the plugin inside a chat,
      or `/release-notes` to open it in its own place.
    - `version`: always 1. It is the version of this file format, not of the plugin.
    - `pluginVersion`: the version of the plugin. Start with `"1.0.0"`. Crosscode keeps each version that the user
      installs, so raise it when you change a plugin that was finished before: the last number for a repair,
      and the middle one for something new.
    - `author`, `homepage`, `license`: only what the user told you. Leave out the rest, and do not make anything up.
    - `icon`: the name of a picture from Apple's SF Symbols, such as `doc.text`, `checklist`, `ant` or `chart.bar`.
    - `opensIn`: the plugin's own place. `"page"` is the whole window, and `"panel"` a narrow panel next to a chat.
      Inside a chat, every plugin is about as wide as a message, so the view has to work there too.
    - `permissions`: only what the plugin needs. Leave out the rest. The user has to agree to each of them.
    - `commands`: each command is a list of words, and the first word is a program. There is no shell, so `|`, `>`
      and `&&` do not work. Read the output in `main.js` instead.
    - `{version}` is a blank that the script fills in. A value can't start with a dash.
      Programs that run code, such as `sh`, `python3` or `node`, can't have blanks.

    ## README.md

    The user sees this when they click on the plugin in the list of plugins. Say in plain words what the plugin does,
    how to use it, and which programs it needs, such as `gh`. Start with a sentence and not with the name, because
    the name is already above it. It is Markdown without pictures. Keep it up to date when you change the plugin.

    ## main.js

    ```js
    plugin({
      state: { version: "", versions: [], notes: "" },

      view: (state) => column([
        choice("Changes since", "version", state.versions),
        button("Write notes", "write", { isMain: true, isEnabled: state.version !== "" }),
        state.notes !== "" && card([markdown(state.notes)]),
        state.notes !== "" && button("Put in message box", "share")
      ]),

      actions: {
        async open(state) {
          const output = await crosscode.run("versions");
          state.versions = output.split("\n").filter((line) => line !== "");
          state.version = state.versions[0] ?? "";
        },
        async write(state) {
          const changes = await crosscode.run("changes", { version: state.version });
          const answer = await crosscode.ask("Write release notes for these commits:\n" + changes, { notes: "string" });
          state.notes = answer.notes;
        },
        async share(state) {
          await crosscode.chat.draft(state.notes);
        }
      }
    });
    ```

    - `state` has all values. Crosscode calls `view` again after each change, so change `state` and nothing else.
    - `view` only describes what to show. It must not change `state` or call `crosscode`.
    - `actions` do the work. Each gets `state` and the argument of the block that was clicked.
    - The action `open` runs once when the plugin opens. Its argument is what the user typed after the name:
      for `@release-notes v2.1` that is `"v2.1"`. It is `""` when there is nothing.
    - While an action is busy, its button shows that. To show more, set a value in `state` and use `loading`.
    - An error stops the action and the user sees its message. Use `try` and `catch` when something may fail.
    - It is plain JavaScript in one file. There is no `import`, `require`, `fetch`, `setTimeout`, HTML or CSS.

    ### Blocks

    Use `null` or `false` in a list of blocks to leave one out.

    | Block | Shows |
    | --- | --- |
    | `column([blocks])`, `row([blocks])` | Blocks below or next to each other |
    | `card([blocks])` | Blocks in a box |
    | `section(title, [blocks])` | Blocks below a title |
    | `split(left, right)` | Two blocks next to each other, for a list with details |
    | `line()` | A thin line |
    | `text(text, style)` | Text. Styles: `"normal"`, `"title"`, `"heading"`, `"soft"`, `"code"`, `"good"`, `"bad"` |
    | `markdown(text)` | Text with Markdown in it |
    | `code(text)`, `diff(text)` | Code, or the output of `git diff` |
    | `note(text)` | A remark that stands out |
    | `loading(text)`, `progress(0.4)` | That something is busy |
    | `field(label, name, { example, isLong, changed })` | A box to type in |
    | `choice(label, name, [options], { changed })` | One option out of a list |
    | `toggle(label, name, { changed })` | A switch, for `true` and `false` |
    | `number(label, name, { smallest, largest, step, changed })` | A number |
    | `checkbox(label, isOn, action, argument)` | A box to check. The action has to change `state` |
    | `button(title, action, { argument, isMain, isEnabled })` | A button. Use `isMain` for one button at most |
    | `link(title, action, argument)` | A small text button |
    | `menu(title, [{ title, action, argument }])` | A button that opens a list of actions |
    | `list(name, [{ id, title, details, note, color }], { changed })` | Rows to choose from |
    | `table(name, [columns], [{ id, cells: [texts] }], { changed })` | A table |

    - `name` is the name of a value in `state`, as text. The block shows that value and changes it.
    - For `list` and `table` that value is the `id` of the chosen row. Use `""` as the name when rows can't be chosen.
    - `changed` is the name of an action to run after the user changed the value.
    - Colors: `"green"`, `"yellow"`, `"orange"`, `"red"`, `"blue"`, `"purple"`, `"gray"`.

    ### Calls

    All of these need `await`.

    | Call | Does |
    | --- | --- |
    | `crosscode.files.list()` | Gives the paths of the project's files. Needs `files` |
    | `crosscode.files.read(path)` | Gives the text of a file. Needs `files` |
    | `crosscode.files.open(path, line)` | Shows a file to the user |
    | `crosscode.run(name, { blank: value })` | Runs a command from `plugin.json` and gives its output. Fails when the command fails |
    | `crosscode.tryToRun(name, { blank: value })` | The same, but gives `{ worked, output, problem }`. For tests and checks |
    | `crosscode.ask(question, shape)` | Asks the user's agent. Needs `agent` |
    | `crosscode.chat.draft(text)` | Puts text in the message box. The user still has to send it |
    | `crosscode.chat.start(text)` | Opens a new session with this text in the message box |
    | `crosscode.store.get(name)`, `crosscode.store.set(name, value)` | Keeps values after the plugin closes |
    | `crosscode.copy(text)` | Copies text |

    `crosscode.ask` sees nothing but the question, so put everything it needs in there. It gives an object with the
    shape that you describe with `"string"`, `"number"`, `"boolean"`, `[one example]` and `{ name: shape }`.
    Without a shape it gives text.

    A plugin can't change files and can't use the internet. For websites such as GitHub, use a command line program
    such as `gh`. To have files changed, write a clear request with `crosscode.chat.draft`.

    ## A chat plugin

    ```json
    {
      "version": 1,
      "id": "bug-report",
      "name": "Bug report",
      "description": "Turns a rough description into a clear bug report",
      "icon": "ant",
      "kind": "chat",
      "canEditFiles": false,
      "form": [
        { "label": "What goes wrong?", "kind": "longText", "example": "The app closes when I..." },
        { "label": "How bad is it?", "kind": "choice", "options": ["Annoying", "Serious"] },
        { "label": "Version", "kind": "text" }
      ]
    }
    ```

    The user fills in the form, and the answers become the first message. `instructions.md` tells the agent
    how to work, in plain sentences. The user can also type `@bug-report` in a chat that is already going on,
    with or without a request behind it, so the instructions must not depend on the form. A chat plugin has no `permissions`, because the user's agent asks for those itself.
    """#
}
