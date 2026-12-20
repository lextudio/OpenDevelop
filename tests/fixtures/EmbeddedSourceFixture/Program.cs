namespace EmbeddedSourceFixture;

/// <summary>A long-running program to attach to; a function breakpoint on Work stops in source the PDB embeds.</summary>
public static class Program
{
	public static void Main()
	{
		while (true)
		{
			Work();
			Thread.Sleep(200);
		}
	}

	static int Work()
	{
		var embeddedMarker = 11; // embedded-source-line
		return embeddedMarker;
	}
}
