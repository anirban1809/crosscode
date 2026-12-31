namespace Crosscode.Core;

/// <summary>
/// The JavaScript that every plugin can use: the functions that make blocks, and "crosscode".
///
/// It is one function, so that a plugin can't reach the parts inside it. The app gives it two
/// functions of its own, and gets back the functions with which it controls the plugin.
/// PluginGuide.cs explains all of this to the agent that writes plugins.
///
/// The script is the same as in Crosscode for the Mac, so that plugins work in both. Change them together.
/// </summary>
internal static class PluginScriptLibrary
{
    public const string Source = """
        (function (sendCall, reportProblem) {
          let definition = null;
          let state = {};
          let nextCall = 1;
          const waitingCalls = new Map();
          const busyActions = new Map();
          const maxWaitingCalls = 20;

          // Checks

          function checkText(block, what, value) {
            if (typeof value !== "string" && typeof value !== "number") {
              throw new Error(block + " needs " + what + " as text.");
            }
            return String(value);
          }

          function checkList(block, what, value) {
            if (!Array.isArray(value)) {
              throw new Error(block + " needs a list of " + what + ".");
            }
            return value;
          }

          function checkStateName(block, name) {
            if (typeof name !== "string" || !Object.hasOwn(state, name)) {
              throw new Error(block + ' uses "' + name + '", but there is no such name in state.');
            }
            return name;
          }

          function checkAction(block, name) {
            if (typeof name !== "string" || !Object.hasOwn(definition.actions, name)) {
              throw new Error(block + ' uses the action "' + name + '", but there is no such name in actions.');
            }
            return name;
          }

          function checkNumber(block, what, value) {
            if (typeof value !== "number" || !Number.isFinite(value)) {
              throw new Error(block + " needs " + what + " as a number.");
            }
            return value;
          }

          function optionalText(value) {
            if (value === undefined || value === null) {
              return undefined;
            }
            return String(value);
          }

          // A view can leave a block out with null or false.
          function checkChildren(block, children) {
            const shown = checkList(block, "blocks", children).filter((child) => child !== null && child !== false);
            for (const child of shown) {
              checkBlock(block, child);
            }
            return shown;
          }

          function checkBlock(place, value) {
            if (value === null || typeof value !== "object" || typeof value.block !== "string") {
              throw new Error(place + " can only have blocks in it, such as text(\"Hello\").");
            }
            return value;
          }

          function makeInput(block, label, name, options) {
            const input = { block, label: optionalText(label) ?? "", name: checkStateName(block, name), value: state[name] };
            if (options.changed !== undefined) {
              input.changeAction = checkAction(block, options.changed);
            }
            return input;
          }

          // Blocks

          const blocks = {
            column: (children) => ({ block: "column", children: checkChildren("column", children) }),
            row: (children) => ({ block: "row", children: checkChildren("row", children) }),
            card: (children) => ({ block: "card", children: checkChildren("card", children) }),
            section: (title, children) => ({
              block: "section", title: checkText("section", "a title", title), children: checkChildren("section", children)
            }),
            split: (left, right) => ({
              block: "split", left: checkBlock("split", left), right: checkBlock("split", right)
            }),
            line: () => ({ block: "line" }),

            text: (text, style = "normal") => ({ block: "text", text: checkText("text", "its text", text), style }),
            markdown: (text) => ({ block: "markdown", text: checkText("markdown", "its text", text) }),
            code: (text) => ({ block: "code", text: checkText("code", "its text", text) }),
            diff: (text) => ({ block: "diff", text: checkText("diff", "its text", text) }),
            note: (text) => ({ block: "note", text: checkText("note", "its text", text) }),
            loading: (text = "") => ({ block: "loading", text: checkText("loading", "its text", text) }),
            progress: (value) => ({ block: "progress", value: checkNumber("progress", "a value from 0 to 1", value) }),

            field: (label, name, options = {}) => ({
              ...makeInput("field", label, name, options),
              example: optionalText(options.example) ?? "",
              isLong: options.isLong === true
            }),
            choice: (label, name, choices, options = {}) => ({
              ...makeInput("choice", label, name, options),
              options: checkList("choice", "options", choices).map((option) => checkText("choice", "each option", option))
            }),
            toggle: (label, name, options = {}) => makeInput("toggle", label, name, options),
            number: (label, name, options = {}) => {
              const smallest = checkNumber("number", "smallest", options.smallest ?? 0);
              const largest = checkNumber("number", "largest", options.largest ?? 100);
              const step = checkNumber("number", "step", options.step ?? 1);
              if (smallest > largest || step <= 0) {
                throw new Error("number needs a largest value above the smallest one, and a step above 0.");
              }
              return { ...makeInput("number", label, name, options), smallest, largest, step };
            },
            checkbox: (label, isOn, action, argument = null) => ({
              block: "checkbox", label: checkText("checkbox", "a label", label), isOn: isOn === true,
              action: checkAction("checkbox", action), argument
            }),

            button: (title, action, options = {}) => ({
              block: "button", title: checkText("button", "a title", title), action: checkAction("button", action),
              argument: options.argument ?? null, isMain: options.isMain === true, isEnabled: options.isEnabled !== false
            }),
            link: (title, action, argument = null) => ({
              block: "link", title: checkText("link", "a title", title), action: checkAction("link", action), argument
            }),
            menu: (title, choices) => ({
              block: "menu", title: checkText("menu", "a title", title),
              choices: checkList("menu", "choices", choices).map((choice) => ({
                title: checkText("menu", "a title for each choice", choice.title),
                action: checkAction("menu", choice.action), argument: choice.argument ?? null
              }))
            }),

            // With an empty name, the user can't choose anything.
            list: (name, items, options = {}) => ({
              ...(name ? makeInput("list", "", name, options) : { block: "list" }),
              items: checkList("list", "items", items).map((item) => ({
                id: checkText("list", "an id for each item", item.id),
                title: checkText("list", "a title for each item", item.title),
                details: optionalText(item.details), note: optionalText(item.note), color: optionalText(item.color)
              }))
            }),
            table: (name, columns, rows, options = {}) => ({
              ...(name ? makeInput("table", "", name, options) : { block: "table" }),
              columns: checkList("table", "columns", columns).map((column) => checkText("table", "each column", column)),
              rows: checkList("table", "rows", rows).map((row) => ({
                id: checkText("table", "an id for each row", row.id),
                cells: checkList("table", "cells in each row", row.cells).map((cell) => optionalText(cell) ?? "")
              }))
            })
          };
          Object.assign(globalThis, blocks);

          // What only the app can do

          function call(name, ...values) {
            if (waitingCalls.size >= maxWaitingCalls) {
              return Promise.reject(new Error("Too many calls at the same time. Wait for some of them first."));
            }
            // Made here, so that an error that comes back later still knows the line of the plugin.
            const problem = new Error();
            const id = nextCall;
            nextCall += 1;
            return new Promise((resolve, reject) => {
              waitingCalls.set(id, { resolve, reject, problem });
              sendCall(id, name, JSON.stringify(values.map((value) => value ?? null)));
            });
          }

          globalThis.crosscode = {
            files: {
              list: () => call("files.list"),
              read: (path) => call("files.read", path),
              open: (path, line) => call("files.open", path, line)
            },
            run: (name, values = {}) => call("run", name, values),
            tryToRun: (name, values = {}) => call("tryToRun", name, values),
            ask: (question, shape) => call("ask", question, shape),
            chat: {
              draft: (text) => call("chat.draft", text),
              start: (text) => call("chat.start", text)
            },
            store: {
              get: (name) => call("store.get", name),
              set: (name, value) => call("store.set", name, value)
            },
            copy: (text) => call("copy", text)
          };

          globalThis.plugin = function (newDefinition) {
            if (definition !== null) {
              throw new Error("plugin(...) can only be called once.");
            }
            if (newDefinition === null || typeof newDefinition !== "object" || typeof newDefinition.view !== "function") {
              throw new Error("plugin(...) needs a view function.");
            }
            definition = { view: newDefinition.view, actions: newDefinition.actions ?? {} };
            for (const name of Object.keys(definition.actions)) {
              if (typeof definition.actions[name] !== "function") {
                throw new Error('The action "' + name + '" is not a function.');
              }
            }
            state = newDefinition.state ?? {};
          };

          // What the app uses

          function report(error) {
            const isError = error !== null && typeof error === "object" && "message" in error;
            if (isError) {
              reportProblem(String(error.message), String(error.stack ?? ""));
            } else {
              reportProblem(String(error), "");
            }
          }

          async function act(name, argument) {
            busyActions.set(name, (busyActions.get(name) ?? 0) + 1);
            try {
              await definition.actions[checkAction("The app", name)](state, argument);
            } catch (error) {
              report(error);
            }
            const remaining = busyActions.get(name) - 1;
            if (remaining === 0) {
              busyActions.delete(name);
            } else {
              busyActions.set(name, remaining);
            }
          }

          return {
            open(request) {
              if (definition === null) {
                throw new Error("main.js has to call plugin({ state, view, actions }).");
              }
              if (Object.hasOwn(definition.actions, "open")) {
                act("open", request);
              }
            },
            act(name, argument) {
              act(name, JSON.parse(argument));
            },
            change(name, value, action) {
              state[name] = JSON.parse(value);
              if (action !== null) {
                act(action, state[name]);
              }
            },
            answer(id, value, problem) {
              const waiting = waitingCalls.get(id);
              waitingCalls.delete(id);
              if (problem === null) {
                waiting.resolve(JSON.parse(value));
              } else {
                waiting.problem.message = problem;
                waiting.reject(waiting.problem);
              }
            },
            view() {
              return JSON.stringify(checkBlock("view", definition.view(state)));
            },
            busyActions() {
              return Array.from(busyActions.keys());
            }
          };
        })
        """;
}
