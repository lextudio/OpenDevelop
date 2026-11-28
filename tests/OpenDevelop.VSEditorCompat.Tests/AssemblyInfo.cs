// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using Xunit;

// Some tests change the shared option registry (AvalonEditorOptionsFactoryService.Default) and restore it; the others read
// it. Running the tests one after another keeps a test from seeing another's intermediate state.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
