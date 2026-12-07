using System;

namespace OpenDevelop.Extensibility
{
	/// <summary>
	/// A service an in-process extension offers ([Contribution] static property), named as VisualStudio.Extensibility's
	/// BrokeredServiceConfiguration: a public interface and the class implementing it, created once on first use. Unlike a
	/// VS brokered service it is an object in the IDE process, not an RPC proxy: other in-process extensions reference the
	/// interface's assembly and get the service from the IDE (<c>SD.GetRequiredService&lt;T&gt;()</c>). The manifest is the
	/// same as for <see cref="HostContribution.ServiceContract"/>, which keeps working.
	/// </summary>
	public sealed class BrokeredServiceConfiguration
	{
		/// <param name="contract">The public interface offered: the extension's own, or an IDE service interface it implements
		/// (such as <c>IEditorControlService</c>).</param>
		/// <param name="implementation">The class implementing it, with a public parameterless constructor.</param>
		public BrokeredServiceConfiguration(Type contract, Type implementation)
		{
			if (implementation == null)
				throw new ArgumentNullException(nameof(implementation));
			// The same rules as a service contract.
			HostContribution = HostContribution.ServiceContract(contract, implementation);
		}

		public Type Contract => HostContribution.Contract!;

		public Type Implementation => HostContribution.Type;

		/// <summary>The equivalent host contribution, which the manifest generator writes.</summary>
		public HostContribution HostContribution { get; }
	}
}
