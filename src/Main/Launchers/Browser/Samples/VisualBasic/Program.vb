Imports System
Imports System.Collections.Generic
Imports System.Linq

Module Program
    Sub Main(args As String())
        Dim names As New List(Of String) From {"WPF", "WebAssembly", "WebGPU"}
        For Each name In names.OrderBy(Function(n) n.Length)
            Dim text = $"Hello, {name}!"
            Console.WriteLine(text)
        Next
        Console.Write("Your name? ")
        Dim answer = Console.ReadLine()
        Console.WriteLine("Hi " & answer)
    End Sub
End Module
