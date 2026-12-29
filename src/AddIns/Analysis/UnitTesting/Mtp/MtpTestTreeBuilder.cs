using System;
using System.Collections.Generic;
using System.Linq;

namespace ICSharpCode.UnitTesting.Mtp
{
	static class MtpTestTreeBuilder
	{
		public static void BuildTree(
			MtpTestProject project,
			TestCollection rootCollection,
			IEnumerable<MtpTestNode> nodes,
			string targetFramework)
		{
			if (project == null)
				throw new ArgumentNullException("project");

			// Only leaf ("action") nodes are actual tests - "group" nodes (assembly/namespace/class
			// groupings the host itself may report) are ignored; the tree below is rebuilt from the
			// leaves using each leaf's declaring-type name, same as VsTestTreeBuilder did from
			// TestCase.FullyQualifiedName.
			var groupedByClass = nodes
				.Where(n => n.NodeType == "action")
				.GroupBy(GetClassName)
				.OrderBy(g => g.Key);

			foreach (var classGroup in groupedByClass) {
				var className = classGroup.Key;
				var classNamespace = GetNamespace(className);
				var shortClassName = GetShortName(className);

				var nsCollection = FindOrCreateNamespace(project, rootCollection, classNamespace);

				var testClass = new MtpTestClass(project, shortClassName);
				foreach (var node in classGroup.OrderBy(n => n.DisplayName)) {
					var method = new MtpTestMethod(project, node, targetFramework);
					testClass.NestedTests.Add(method);
				}

				nsCollection.Add(testClass);
			}
		}

		static TestCollection FindOrCreateNamespace(MtpTestProject project, TestCollection rootCollection, string ns)
		{
			if (string.IsNullOrEmpty(ns))
				return rootCollection;

			foreach (var node in rootCollection.OfType<TestNamespace>()) {
				if (ns == node.NamespaceName)
					return node.NestedTests;
				if (ns.StartsWith(node.NamespaceName + ".", StringComparison.Ordinal))
					return FindOrCreateNamespace(project, node.NestedTests, ns);
			}

			var parts = ns.Split('.');
			var displayName = parts.Last();

			var newNs = new TestNamespace(project, ns, displayName);
			rootCollection.Add(newNs);
			return newNs.NestedTests;
		}

		static string GetClassName(MtpTestNode node)
		{
			if (!string.IsNullOrEmpty(node.LocationType))
				return node.LocationType!;

			// Fallback for hosts that don't report location.type (e.g. NUnit's MTP/VSTest bridge):
			// treat everything up to the last dot in the display name as the "class".
			var fqn = node.DisplayName;
			int lastDot = fqn.LastIndexOf('.');
			return lastDot < 0 ? fqn : fqn.Substring(0, lastDot);
		}

		static string GetNamespace(string className)
		{
			int lastDot = className.LastIndexOf('.');
			return lastDot < 0 ? string.Empty : className.Substring(0, lastDot);
		}

		static string GetShortName(string className)
		{
			int lastDot = className.LastIndexOf('.');
			return lastDot < 0 ? className : className.Substring(lastDot + 1);
		}

		/// <summary>
		/// Refreshes a framework's subtree from a new discovery result while reusing the existing
		/// model objects by display name. ModelCollectionTreeNode keys its child nodes by model
		/// identity, so replacing models wholesale (BuildTree into a cleared collection) also
		/// drops every node's IsExpanded - which silently collapses whatever the user or a test
		/// had expanded whenever a (build-triggered) re-discovery lands. Reusing the same model
		/// objects keeps their nodes, and the expansion state, alive.
		/// </summary>
		/// <param name="confirmed">Whether the test host reported the nodes. Only then a class that is not among them is
		/// gone: the scan of the sources does not know inherited tests and the attributes of every framework.</param>
		public static void UpdateTree(
			MtpTestProject project,
			TestCollection rootCollection,
			IEnumerable<MtpTestNode> nodes,
			string targetFramework,
			bool confirmed)
		{
			if (project == null)
				throw new ArgumentNullException("project");

			var groupedByClass = nodes
				.Where(n => n.NodeType == "action")
				.GroupBy(GetClassName)
				.OrderBy(g => g.Key)
				.ToList();

			foreach (var classGroup in groupedByClass) {
				var className = classGroup.Key;
				var classNamespace = GetNamespace(className);
				var shortClassName = GetShortName(className);

				var nsCollection = FindOrCreateNamespace(project, rootCollection, classNamespace);

				var testClass = nsCollection.OfType<MtpTestClass>().FirstOrDefault(c => c.DisplayName == shortClassName);
				if (testClass == null) {
					testClass = new MtpTestClass(project, shortClassName);
					nsCollection.Add(testClass);
				}

				var methodNames = classGroup.Select(n => n.DisplayName).ToHashSet(StringComparer.Ordinal);
				foreach (var gone in testClass.NestedTests.OfType<MtpTestMethod>()
					         .Where(m => !methodNames.Contains(m.DisplayName)).ToList())
					testClass.NestedTests.Remove(gone);
				foreach (var node in classGroup.OrderBy(n => n.DisplayName)) {
					var existingMethod = testClass.NestedTests.OfType<MtpTestMethod>()
						.FirstOrDefault(m => m.DisplayName == node.DisplayName);
					if (existingMethod == null)
						testClass.NestedTests.Add(new MtpTestMethod(project, node, targetFramework));
					else
						existingMethod.UpdateNode(node);
				}
			}

			// Drop the classes that disappeared in the new result, and namespaces that have none left.
			if (confirmed)
				RemoveGoneClasses(rootCollection, string.Empty, groupedByClass.Select(g => g.Key).ToHashSet(StringComparer.Ordinal));
			RemoveEmptyNamespaces(rootCollection);
		}

		static void RemoveGoneClasses(TestCollection collection, string namespaceName, HashSet<string> classNames)
		{
			foreach (var gone in collection.OfType<MtpTestClass>()
				         .Where(c => !classNames.Contains(namespaceName.Length == 0 ? c.DisplayName : namespaceName + "." + c.DisplayName)).ToList())
				collection.Remove(gone);
			foreach (var ns in collection.OfType<TestNamespace>())
				RemoveGoneClasses(ns.NestedTests, ns.NamespaceName, classNames);
		}

		static void RemoveEmptyNamespaces(TestCollection rootCollection)
		{
			foreach (var ns in rootCollection.OfType<TestNamespace>().ToList()) {
				RemoveEmptyNamespaces(ns.NestedTests);
				if (ns.NestedTests.Count == 0)
					rootCollection.Remove(ns);
			}
		}
	}
}
