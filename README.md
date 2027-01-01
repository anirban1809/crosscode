<p align="center">
  <img src="icons/app-icon.png" width="128" alt="Crosscode app icon">
</p>

<h1 align="center">Crosscode</h1>

<p align="center">A native app for Mac and Windows for working with coding agents, and for understanding what they change.</p>

![A chat in Crosscode, with the agent's changes next to it](screenshots/1-chat-dark.png)

Crosscode runs the coding agents that are already on your computer, with your own sign-in. It puts them in one window, together with your code, a terminal and a clear view of every change.

## Agents

| Agent | Program |
| --- | --- |
| Claude Code | `claude` |
| Codex | `codex` |
| Antigravity | `agy` |
| OpenCode | `opencode` |
| Grok Build | `grok` |
| Muse Code | `muse` |
| Kiro | `kiro-cli` |
| OpenRouter | `claude`, with your OpenRouter key |

You need at least one of them. If an agent is missing, Crosscode can install it for you, and it shows you the command first. Your OpenRouter key is kept in the macOS Keychain, or in the Windows Credential Manager.

## What you can do

**Review changes one step at a time.** In "Step by step", the agent makes a plan first, then stops after each step. You see what changed, why, and what the agent decided against. You can ask for changes, get a second opinion from another agent, or accept the step.

![A plan with three steps, and the reasons for the changes in the second one](screenshots/2-steps-dark.png)

**Ask about your code while you read it.** The built-in editor has search, tabs and threads about the lines you select. With a language server, it also finds mistakes and goes to definitions in Go, Rust, Swift, C, TypeScript, Python and Ruby.

![The editor, with a question about the selected lines](screenshots/9-code-dark.png)

**And more:**

- **Keep your work safe.** An agent can work in its own git worktree on a new branch, or directly in your project folder. Either way, you can discard its changes. In a normal chat, you can also go back to an earlier message.
- **Decide what agents may do.** Choose a permission mode for each session, from asking before each edit to allowing everything.
- **Check every change.** Set a command such as `npm test`, and Crosscode runs it after each change and shows the result.
- **Use your skills everywhere.** Type `/` and the name of a skill to use it with any agent, not only the one that has it.
- **Make plugins.** Describe what you want, and an agent writes the plugin while you watch a live preview. Type `@` and its name to use it right in a chat. Click a plugin to read about it and its author, see what changed in each version, or go back to an earlier one.
- **Set up git and programming languages.** If a project needs something that is not on your computer, Crosscode offers to install it, and shows you the command first. It then sets up the search path and variables, for agents and for your terminal. It knows Git, C and C++, Go, Java, .NET, Node.js, PHP, Python, Ruby, Rust and Swift.
- **Use the terminal.** It opens next to or below your work, and is based on the engine of [Ghostty](https://ghostty.org).
- **Make it yours.** Choose light or dark, and one of six color schemes: Crosscode, Catppuccin, Gruvbox, Neutral, Nord or Solarized.

## Build it

There is no download yet, so you build the app yourself.

### On a Mac

You need macOS 14 or later, and Xcode with Swift 6. It was last checked with Xcode 26.6.

```bash
git clone https://github.com/anirban1809/crosscode.git
cd crosscode/Crosscode
xcodebuild -project Crosscode.xcodeproj -scheme Crosscode -configuration Debug -derivedDataPath build build -quiet
open build/Build/Products/Debug/Crosscode.app
```

You can also open `Crosscode/Crosscode.xcodeproj` in Xcode and press Run.

### On Windows

You need Windows 10 or 11, [Git](https://git-scm.com) and the [.NET SDK 10](https://dotnet.microsoft.com/download).

```bash
git clone https://github.com/anirban1809/crosscode.git
cd crosscode/Windows
dotnet run --project Crosscode
```

To make a folder that also runs on computers without .NET, run `./publish.sh` in Git Bash. Add `arm64` for a computer with an Arm processor.

## Work on it

The Mac app is in `Crosscode/Crosscode`. Everything that needs no window is in the Swift package `Crosscode/CrosscodeCore`, together with the tests:

```bash
cd Crosscode/CrosscodeCore
swift test
```

The Windows app is in `Windows/Crosscode`, and its logic and tests are in `Windows/Crosscode.Core` and `Windows/Crosscode.Core.Tests`:

```bash
cd Windows
dotnet run --project Crosscode.Core.Tests
```

Crosscode keeps its data in `~/Library/Application Support/Crosscode`, or in `%LOCALAPPDATA%\Crosscode` on Windows. Set `CROSSCODE_HOME` to another folder to keep your real sessions apart while you develop.

[CLAUDE.md](CLAUDE.md) explains how the code fits together.
