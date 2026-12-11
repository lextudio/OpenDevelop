using System;
using System.Collections.Generic;
using System.Linq;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>A service an extension shares between processes (OpenDevelop.Extensibility's BrokeredServiceConfiguration with a name), as its manifest lists it.</summary>
	public sealed class BrokeredServiceDescriptor
	{
		/// <summary>The AddInTree path of the installed extensions' services.</summary>
		public const string Path = "/OpenDevelop/Extensibility/BrokeredServices";

		readonly Func<Type> implementationType;

		public BrokeredServiceDescriptor(string name, Version version, string contract, Func<Type> implementationType)
		{
			Name = name ?? throw new ArgumentNullException(nameof(name));
			Version = version ?? throw new ArgumentNullException(nameof(version));
			Contract = contract ?? throw new ArgumentNullException(nameof(contract));
			this.implementationType = implementationType ?? throw new ArgumentNullException(nameof(implementationType));
		}

		public string Name { get; }

		public Version Version { get; }

		/// <summary>The full name of the interface the implementation is served as.</summary>
		public string Contract { get; }

		/// <summary>Loads the extension's assembly on first use.</summary>
		public Type ImplementationType => implementationType();

		/// <summary>
		/// The service of <paramref name="services"/> for a client that asks for <paramref name="version"/>: of that name and
		/// major version and at least that version, the highest if there are several; null when there is none.
		/// </summary>
		public static BrokeredServiceDescriptor Find(IEnumerable<BrokeredServiceDescriptor> services, string name, Version version)
			=> services.Where(s => string.Equals(s.Name, name, StringComparison.Ordinal) && s.Version.Major == version.Major && s.Version >= version)
				.OrderByDescending(s => s.Version).FirstOrDefault();
	}

	/// <summary>
	/// Creates <see cref="BrokeredServiceDescriptor"/> items.
	/// </summary>
	/// <attribute name="name" use="required">The service's name.</attribute>
	/// <attribute name="version" use="required">Its version.</attribute>
	/// <attribute name="contract" use="required">The full name of its interface.</attribute>
	/// <attribute name="class" use="required">The class implementing it; loaded on first use.</attribute>
	/// <usage>Only in /OpenDevelop/Extensibility/BrokeredServices</usage>
#pragma warning disable OD0001 // The IDE's own AddIn tree: the generated manifests are read through it.
	public sealed class BrokeredServiceDoozer : IDoozer
#pragma warning restore OD0001
	{
		public bool HandleConditions => false;

		public object BuildItem(BuildItemArgs args)
		{
			Codon codon = args.Codon;
			AddIn addIn = args.AddIn;
			return new BrokeredServiceDescriptor(codon["name"], Version.Parse(codon["version"]), codon["contract"],
				() => addIn.FindType(codon["class"]) ?? throw new InvalidOperationException("Cannot find the class of service " + codon["name"]));
		}
	}
}
