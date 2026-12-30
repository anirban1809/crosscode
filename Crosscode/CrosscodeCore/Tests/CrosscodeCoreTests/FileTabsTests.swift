import Testing
@testable import CrosscodeCore

@Suite struct FileTabsTests {
    private func makeTabs(_ paths: [String]) -> FileTabs {
        var tabs = FileTabs()
        for path in paths {
            tabs.open(path)
        }
        return tabs
    }

    @Test func opensEachFileOnce() {
        var tabs = makeTabs(["a.ts", "b.ts", "c.ts"])
        #expect(tabs.selectedPath == "c.ts")
        tabs.open("a.ts")
        #expect(tabs.paths == ["a.ts", "b.ts", "c.ts"])
        #expect(tabs.selectedPath == "a.ts")
    }

    @Test func showsANeighborAfterClosing() {
        var tabs = makeTabs(["a.ts", "b.ts", "c.ts"])
        tabs.open("b.ts")
        tabs.close("b.ts")
        #expect(tabs.selectedPath == "c.ts")
        tabs.close("c.ts")
        #expect(tabs.selectedPath == "a.ts")
        tabs.close("a.ts")
        #expect(tabs == FileTabs())
    }

    @Test func keepsTheFileOnScreenWhenAnotherOneCloses() {
        var tabs = makeTabs(["a.ts", "b.ts", "c.ts"])
        tabs.close("a.ts")
        tabs.close("not open.ts")
        #expect(tabs.paths == ["b.ts", "c.ts"])
        #expect(tabs.selectedPath == "c.ts")
        tabs.closeOthers("b.ts")
        #expect(tabs == makeTabs(["b.ts"]))
    }

    @Test func goesAroundInBothDirections() {
        var tabs = makeTabs(["a.ts", "b.ts", "c.ts"])
        #expect(tabs.nextPath == "a.ts")
        #expect(tabs.previousPath == "b.ts")
        tabs.open("a.ts")
        #expect(tabs.previousPath == "c.ts")
        #expect(FileTabs().nextPath == nil)
    }

    @Test func findsFilesWithTheSameName() {
        let tabs = makeTabs(["web/index.ts", "api/index.ts", "main.ts"])
        #expect(tabs.sharesItsName("web/index.ts"))
        #expect(!tabs.sharesItsName("main.ts"))
    }
}
