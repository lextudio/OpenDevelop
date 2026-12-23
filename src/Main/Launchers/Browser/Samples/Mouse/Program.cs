// A program that takes the whole terminal and draws where the mouse is pressed, dragged and turned. In the terminal: cd /ide/samples/Mouse && dotnet run
int width = Console.WindowWidth, height = Console.WindowHeight, count = 0;
Console.Write("\e[?1049h\e[?1002h\e[?1006h\e[?25l\e[2J"); // The other screen, reports of buttons and drags, no cursor.
Console.Write($"\e[1;1H\e[7m{$" {width} x {height}  Press, drag, turn the wheel. q ends.".PadRight(width)}\e[0m");
while (true)
{
    ConsoleKeyInfo key = Console.ReadKey(intercept: true);
    if (key.KeyChar == 'q')
        break;
    if (key.Key == ConsoleKey.Escape && ReadReport() is { } report)
        Draw(report);
}
Console.Write("\e[?1006l\e[?1002l\e[?25h\e[?1049l");
Console.WriteLine($"{count} mouse events");

// [<button;column;row and M, or m when the button goes up
static (int Button, int Column, int Row, bool IsUp)? ReadReport()
{
    string text = "";
    do
        text += Console.ReadKey(intercept: true).KeyChar;
    while (!char.IsLetter(text[^1]));
    return text.StartsWith("[<") && text[2..^1].Split(';').Select(int.Parse).ToArray() is [var button, var column, var row]
        ? (button, column, row, text[^1] == 'm') : null;
}

void Draw((int Button, int Column, int Row, bool IsUp) report)
{
    (string what, int color) = report switch
    {
        { Button: 64 } => ("wheel up", 43),
        { Button: > 64 } => ("wheel down", 43),
        { IsUp: true } => ("release", 41),
        _ when (report.Button & 32) != 0 => ("drag", 46),
        _ => ("press", 42),
    };
    count++;
    if (report.Row > 1 && report.Row < height)
        Console.Write($"\e[{report.Row};{report.Column}H\e[{color}m \e[0m");
    Console.Write($"\e[{height};1H{$"{count}: {what} {report.Column},{report.Row}".PadRight(width - 1)}");
}
