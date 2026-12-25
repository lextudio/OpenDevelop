using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

using ICSharpCode.SharpDevelop.Logging;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What the IDE does after an exception on the UI thread, above all when its dialog cannot be shown either.</summary>
public class DispatcherExceptionsTests
{
    readonly List<string> log = new();
    readonly List<bool> questions = new();
    bool? answer = true;
    bool canGoOn = true;

    DispatcherExceptions Create() => new(
        Dispatcher.CurrentDispatcher,
        (_, partIsHidden) => { questions.Add(partIsHidden); return answer; },
        () => canGoOn,
        (message, _) => log.Add(message));

    [UIFact]
    public void TheUsersAnswerDecides()
    {
        DispatcherExceptions exceptions = Create();
        Assert.True(exceptions.Handle(new InvalidOperationException("one")));
        answer = false;
        Assert.False(exceptions.Handle(new InvalidOperationException("one")));
        Assert.Equal([false, false], questions);
        Assert.Equal(2, log.Count);
    }

    [UIFact]
    public void ADialogThatCannotBeShown_DoesNotEndTheProgram_AndIsNotTriedAgainForTheSameException()
    {
        answer = null;
        DispatcherExceptions exceptions = Create();
        for (int i = 0; i < 1000; i++)
            Assert.True(exceptions.Handle(new InvalidOperationException("one")));
        Assert.Single(questions);
        Assert.Single(log);

        // Another exception is another question.
        Assert.True(exceptions.Handle(new InvalidOperationException("two")));
        Assert.Equal(2, questions.Count);
    }

    [UIFact]
    public void ADialogThatCannotBeShown_EndsTheProgram_WhenThereIsNothingToGoOnWith()
    {
        answer = null;
        canGoOn = false;
        Assert.False(Create().Handle(new InvalidOperationException("one")));
    }

    [UIFact]
    public void AnElementThatCannotBeLaidOut_IsHidden_SoThatOtherWindowsWork_AndComesBackWhenItCan()
    {
        var failing = new FailingElement { Text = "bad" };
        var window = new Grid { Children = { new Border { Child = failing } } };
        window.Measure(new Size(100, 100));
        window.Arrange(new Rect(0, 0, 100, 100));
        failing.Fails = true;
        failing.InvalidateMeasure();
        Exception exception = Assert.Throws<InvalidOperationException>(window.UpdateLayout);

        // The pass of the thread fails for every window as long as the element takes part.
        var dialog = new Grid { Children = { new Button { Content = "Continue" } } };
        Assert.Throws<InvalidOperationException>(() => LayOut(dialog));

        DispatcherExceptions exceptions = Create();
        Assert.True(exceptions.Handle(exception));
        Assert.Equal([true], questions);
        Assert.True(exceptions.IsHiding);
        Assert.Equal(Visibility.Collapsed, failing.Visibility);
        LayOut(dialog);

        // Still wrong: it stays hidden, and nobody is asked again.
        exceptions.ShowHiddenAgain();
        Assert.Equal(Visibility.Collapsed, failing.Visibility);
        Assert.True(exceptions.Handle(new InvalidOperationException(exception.Message)));
        Assert.Single(questions);
        LayOut(dialog);

        failing.Fails = false;
        exceptions.ShowHiddenAgain();
        Assert.False(exceptions.IsHiding);
        Assert.Equal(Visibility.Visible, failing.Visibility);
        Assert.True(failing.IsMeasureValid);

        // The next time is a new event for the user.
        failing.Fails = true;
        failing.InvalidateMeasure();
        exception = Assert.Throws<InvalidOperationException>(window.UpdateLayout);
        Assert.True(exceptions.Handle(exception));
        Assert.Equal([true, true], questions);
    }

    static void LayOut(UIElement element)
    {
        element.InvalidateMeasure();
        element.Measure(new Size(50, 50));
        element.Arrange(new Rect(0, 0, 50, 50));
        element.UpdateLayout();
    }

    sealed class FailingElement : FrameworkElement
    {
        public bool Fails { get; set; }
        public string Text { get; set; } = "";

        protected override Size MeasureOverride(Size availableSize)
            => Fails ? throw new InvalidOperationException("The text '" + Text + "' cannot be measured.") : new Size(10, 10);
    }
}
