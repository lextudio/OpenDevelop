' Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
' 
' Permission is hereby granted, free of charge, to any person obtaining a copy of this
' software and associated documentation files (the "Software"), to deal in the Software
' without restriction, including without limitation the rights to use, copy, modify, merge,
' publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
' to whom the Software is furnished to do so, subject to the following conditions:
' 
' The above copyright notice and this permission notice shall be included in all copies or
' substantial portions of the Software.
' 
' THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
' INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
' PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
' FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
' OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
' DEALINGS IN THE SOFTWARE.

Imports System.Collections.Generic
Imports ICSharpCode.SharpDevelop.Gui.OptionPanels
Imports ICSharpCode.SharpDevelop.Project

Namespace OptionPanels
	''' <summary>
	''' Interaction logic for BuildOptionsXaml.xaml
	''' </summary>
	Public Partial Class BuildOptions
		Inherits ProjectOptionPanel
		Public Sub New()
			InitializeComponent()
			DataContext = Me

		End Sub


		Public ReadOnly Property DefineConstants() As ProjectProperty(Of String)
			Get
				Return GetProperty("DefineConstants", "", TextBoxEditMode.EditRawProperty)
			End Get
		End Property

		Public ReadOnly Property Optimize() As ProjectProperty(Of Boolean)
			Get
				Return GetProperty("Optimize", False, PropertyStorageLocations.ConfigurationSpecific)
			End Get
		End Property

		Public ReadOnly Property RemoveIntegerChecks() As ProjectProperty(Of String)
			Get
				Return GetProperty("RemoveIntegerChecks", "", TextBoxEditMode.EditRawProperty)
			End Get
		End Property

		Public ReadOnly Property OptionExplicit() As ProjectProperty(Of String)
			Get
				Return GetProperty("OptionExplicit", "", TextBoxEditMode.EditRawProperty)
			End Get
		End Property

		Public ReadOnly Property OptionStrict() As ProjectProperty(Of String)
			Get
				Return GetProperty("OptionStrict", "Off", TextBoxEditMode.EditRawProperty)
			End Get
		End Property

		Public ReadOnly Property OptionCompare() As ProjectProperty(Of String)
			Get
				Return GetProperty("OptionCompare", "Binary", TextBoxEditMode.EditRawProperty)
			End Get
		End Property

		Public ReadOnly Property OptionInfer() As ProjectProperty(Of String)
			Get
				Return GetProperty("OptionInfer", "Off", TextBoxEditMode.EditRawProperty)
			End Get
		End Property


		#Region "OptionItems"

		Private m_optionExplicitChoice As ProjectValueChoice

		Public ReadOnly Property OptionExplicitChoice() As ProjectValueChoice
			Get
				If m_optionExplicitChoice Is Nothing Then
					m_optionExplicitChoice = New ProjectValueChoice(OptionExplicit, {New KeyItemPair("Off", "Explicit Off"), New KeyItemPair("On", "Explicit On")})
				End If
				Return m_optionExplicitChoice
			End Get
		End Property

		Private m_optionStrictChoice As ProjectValueChoice

		Public ReadOnly Property OptionStrictChoice() As ProjectValueChoice
			Get
				If m_optionStrictChoice Is Nothing Then
					m_optionStrictChoice = New ProjectValueChoice(OptionStrict, {New KeyItemPair("Off", "Strict Off"), New KeyItemPair("On", "Strict On")})
				End If
				Return m_optionStrictChoice
			End Get
		End Property

		Private m_optionCompareChoice As ProjectValueChoice

		Public ReadOnly Property OptionCompareChoice() As ProjectValueChoice
			Get
				If m_optionCompareChoice Is Nothing Then
					m_optionCompareChoice = New ProjectValueChoice(OptionCompare, {New KeyItemPair("Binary", "Compare Binary"), New KeyItemPair("Text", "Compare Text")})
				End If
				Return m_optionCompareChoice
			End Get
		End Property

		Private m_optionInferChoice As ProjectValueChoice

		Public ReadOnly Property OptionInferChoice() As ProjectValueChoice
			Get
				If m_optionInferChoice Is Nothing Then
					m_optionInferChoice = New ProjectValueChoice(OptionInfer, {New KeyItemPair("Off", "Infer Off"), New KeyItemPair("On", "Infer On")})
				End If
				Return m_optionInferChoice
			End Get
		End Property

		#End Region

		#Region "overrides"


		Protected Overrides Sub Initialize()
			MyBase.Initialize()
			buildOutput.Initialize(Me)
			Me.buildAdvanced.Initialize(Me)
			Me.errorsAndWarnings.Initialize(Me)
			Me.treatErrorsAndWarnings.Initialize(Me)
		End Sub
		#End Region
	End Class
End Namespace
