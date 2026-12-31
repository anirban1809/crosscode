using System.Text;

namespace Crosscode.AcpTestHelper;

/// <summary>
/// Input and output as real agents use them: UTF-8, and "\n" at the end of each line on every system.
/// </summary>
internal static class Streams
{
    private static readonly UTF8Encoding Encoding = new(encoderShouldEmitUTF8Identifier: false);

    public static readonly StreamReader Input = new(Console.OpenStandardInput(), Encoding);
    private static readonly Stream Output = Console.OpenStandardOutput();
    private static readonly Stream ErrorOutput = Console.OpenStandardError();

    public static void Print(string text) => Output.Write(Encoding.GetBytes(text));
    public static void PrintLine(string line) => Print(line + "\n");
    public static void PrintError(string line) => ErrorOutput.Write(Encoding.GetBytes(line + "\n"));
}
