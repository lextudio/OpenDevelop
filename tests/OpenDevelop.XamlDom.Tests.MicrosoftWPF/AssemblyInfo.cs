using Xunit;

// One test at a time. Each test uses WPF on a thread of its own, and test classes running side by side can be the first to
// use it together: on Windows CI (run 48396537871) every test then hung from the first one on, as two threads waiting for
// each other's type initializers do. Alone, the whole suite takes about two seconds.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
