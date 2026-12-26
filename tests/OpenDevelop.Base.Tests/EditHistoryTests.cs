using ICSharpCode.FormsDesigner.Services;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Undo in the Windows Forms designer: the documents are here the design and the user's code.</summary>
public class EditHistoryTests
{
	sealed record Form(string Design, string Code);

	readonly EditHistory<Form> history = new((one, other) => one == other, (last, current) => last.Design == current.Design,
		(form, from, current, back) => form.Code == from.Code || back && EditHistory<Form>.OnlyAdds(form.Code, from.Code) ? form with { Code = current.Code } : null);

	Form? Step(bool isRedo, Form current)
	{
		var next = history.Next(isRedo, current);
		if (next != null) history.Step(isRedo, current, next);
		return next;
	}

	[Fact]
	public void StepsGoBackAndForth()
	{
		var (a, b, c, d) = (new Form("a", ""), new Form("b", ""), new Form("c", ""), new Form("d", ""));
		history.Add(a, b);
		history.Add(b, c);
		Assert.Equal(b, Step(false, c));
		Assert.Equal(a, Step(false, b));
		Assert.False(history.CanUndo);
		Assert.Null(Step(false, a));
		Assert.Equal(b, Step(true, a));
		history.Add(b, d);
		Assert.False(history.CanRedo);
		Assert.Equal(b, Step(false, d));
	}

	[Fact]
	public void AnEditThatChangedNothing_IsNoStep()
	{
		var (a, b) = (new Form("a", ""), new Form("b", ""));
		Assert.True(history.Add(a, b));
		Assert.Equal(a, Step(false, b));
		Assert.False(history.Add(a, new Form("a", "")));
		Assert.False(history.CanUndo);
		Assert.Equal(b, Step(true, a));
	}

	[Fact]
	public void TypedCode_StaysWhenTheDesignGoesBack()
	{
		history.Add(new("empty", "{}"), new("button", "{}"));
		history.Add(new("button", "{}"), new("button.Click", "{Click(){}}"));
		history.Add(new("button.Click", "{Click(){}}"), new("moved", "{Click(){}}"));
		const string typed = "{Click(){Close();}}";
		Assert.Equal(new("button.Click", typed), Step(false, new("moved", typed)));
		// The event is free again, the method stays.
		Assert.Equal(new("button", typed), Step(false, new("button.Click", typed)));
		Assert.Equal(new("empty", typed), Step(false, new("button", typed)));
		Assert.Equal(new("button", typed), Step(true, new("empty", typed)));
	}

	[Fact]
	public void AStepThatChangedTheCode_IsTheEnd()
	{
		history.Add(new("button1", "button1.Text"), new("okButton", "okButton.Text"));
		history.Add(new("okButton", "okButton.Text"), new("moved", "okButton.Text"));
		Assert.Equal(new("okButton", "okButton.Text;"), Step(false, new("moved", "okButton.Text;")));
		Assert.False(history.CanUndo);
		Assert.True(history.CanRedo);
		// The design itself was changed elsewhere.
		Assert.Null(Step(true, new("typed", "okButton.Text;")));
	}
}
