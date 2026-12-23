// Colors, a line of input, and a menu with the arrow keys. Run it with F5, or in the terminal: cd /ide/samples/Menu && dotnet run
Console.ForegroundColor = ConsoleColor.Green;
Console.WriteLine($"A terminal of {Console.WindowWidth} x {Console.WindowHeight}");
Console.ResetColor();

Console.Write("Your name: ");
string? name = Console.ReadLine();
Console.WriteLine($"Hello, {name}! 你好！");

string[] choices = ["WPF", "WebAssembly", "WebGPU"];
int chosen = 0;
Console.WriteLine("Choose with the arrow keys and Enter:");
while (true)
{
    for (int i = 0; i < choices.Length; i++)
    {
        if (i == chosen)
            Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine((i == chosen ? "> " : "  ") + choices[i]);
        Console.ResetColor();
    }
    ConsoleKey key = Console.ReadKey(intercept: true).Key;
    if (key == ConsoleKey.Enter)
        break;
    int step = key == ConsoleKey.DownArrow ? 1 : key == ConsoleKey.UpArrow ? choices.Length - 1 : 0;
    chosen = (chosen + step) % choices.Length;
    Console.Write($"\e[{choices.Length}A"); // Up again.
}
Console.WriteLine($"You chose {choices[chosen]}.");
return chosen;
