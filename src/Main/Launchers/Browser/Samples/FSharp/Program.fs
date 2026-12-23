module Program

type Shape =
    | Circle of radius: float
    | Square of side: float

let area shape =
    match shape with
    | Circle r -> System.Math.PI * r * r
    | Square s -> s * s

[<EntryPoint>]
let main args =
    let shapes = [ Circle 1.0; Square 2.0 ]
    for shape in shapes do
        let size = area shape
        printfn "%A has %.2f" shape size
    printf "Your name? "
    let answer = System.Console.ReadLine()
    printfn "Hi %s" answer
    0
