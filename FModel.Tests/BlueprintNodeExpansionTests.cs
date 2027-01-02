using CUE4Parse.UE4.Objects.UObject;
using System;
using System.Collections.Generic;
using System.Linq;
using FModel.Viewers.BlueprintGraph;
using UEBlueprintGraphViewer;
using UEBlueprintGraphViewer.Decompiler;
using UEBlueprintGraphViewer.Engine;
using UEBlueprintGraphViewer.Nodes;
using Xunit;
using static UEBlueprintGraphViewer.Engine.EngineBPData;
using static UEBlueprintGraphViewer.Engine.EngineEnums;
using static UEBlueprintGraphViewer.Engine.Utils;

namespace FModel.Tests;

/// <summary>
/// The decompiler's step that puts back nodes the Blueprint compiler replaced with several others, on small graphs shaped
/// like the ones the editor samples (group 17) decompile to.
/// </summary>
public class BlueprintNodeExpansionTests
{
    private const string Guid = "6165AA2948D337A37ADE2FA88C479708";
    private readonly BPGraph _graph = new();

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the second node using it is a macro
    public void SharedSelect_BecomesOneSelect_AndKeepsTheFlow(bool macro)
    {
        var (start, first) = (Event("Start"), Print());
        BPNode second = macro ? Add(new K2Node_MacroInstance([In("Exec", PinType.exec), In("Input Object", PinType.String)], [Out("Is Valid", PinType.exec)], "Is Valid", null)) : Print();
        var (index, option) = (Temp("Temp_bool_Variable", PinType.Bool), Temp("Temp_name_Variable", PinType.Name));
        var end = start.ExecOutPin;
        foreach (var print in new[] { first, second })
        {
            end = Assign(end, option, "TrueName");
            end = Assign(end, index, Get("BoolProp", PinType.Bool));
            Connect(end, print.Input[0]);
            var select = Add(new K2Node_Select(In("Index", PinType.Bool), [In("false", PinType.Name), In("true", PinType.Name)], null));
            Connect(Get("NameProp", PinType.Name), select.Cases[0]);
            Connect(option.VarPin, select.Cases[1]);
            Connect(index.VarPin, select.IndexPin);
            Connect(select.Output[0], print.Input[1]);
            end = print.ExecOutPin;
        }

        Collapse();

        var merged = Assert.Single(_graph.Nodes.OfType<K2Node_Select>());
        Assert.Equal([first.Input[1], second.Input[1]], merged.Output[0].LinkedTo);
        Assert.Equal("TrueName", merged.Cases[1].Value);
        Assert.Equal("BoolProp", ((K2Node_VariableGet) merged.IndexPin.LinkedTo.Single().ParentNode).Property.Name);
        Assert.Equal(first.ExecPin, start.ExecOutPin!.LinkedTo.Single());
        Assert.Equal(second.Input[0], first.ExecOutPin!.LinkedTo.Single());
        Assert.Equal(2, _graph.Nodes.OfType<K2Node_VariableGet>().Count()); // the second copy's getters went with it
        AssertClean();
    }

    /// <summary>The compiler evaluates a pure node for every node that uses it, each time into the variable that belongs to the node.</summary>
    [Theory]
    [InlineData("CallFunc_Add_IntInt_ReturnValue", "1", true)]
    [InlineData("CallFunc_Add_IntInt_ReturnValue_1", "1", false)] // placed twice
    [InlineData("CallFunc_Add_IntInt_ReturnValue", "2", false)]   // can't be, so nothing is lost if it is
    public void PureNode_UsedTwice_IsOneNode(string secondVariable, string secondValue, bool merges)
    {
        var start = Event("Start");
        var end = start.ExecOutPin;
        List<BPNode> sums = [], users = [];
        foreach (var (variable, value) in new[] { ("CallFunc_Add_IntInt_ReturnValue", "1"), (secondVariable, secondValue) })
        {
            var sum = Operator("Add_IntInt", Get("Count", PinType.Int), value);
            sum.Pure = true;
            new LocalVariablesStorage().Create(variable, sum.Output[0]);
            var print = Print();
            Connect(sum.Output[0], print.Input[1]);
            Connect(end, print.ExecPin);
            end = print.ExecOutPin;
            sums.Add(sum);
            users.Add(print);
        }

        NodeExpansions.MergeCopies(_graph, message => Assert.Fail(message));

        Assert.Equal(merges ? 1 : 2, _graph.Nodes.OfType<K2Node_PromotableOperator>().Count());
        Assert.Equal(merges ? 1 : 2, _graph.Nodes.OfType<K2Node_VariableGet>().Count()); // the copy's getter goes with it
        Assert.Equal(sums[merges ? 0 : 1].Output[0], users[1].Input[1].LinkedTo.Single());
        AssertClean();

        foreach (var getter in _graph.Nodes.OfType<K2Node_VariableGet>()) getter.Pure = true;
        _graph.LayoutNodesMsagl(null);
        Assert.All(_graph.Nodes.Where(n => n.Pure), n => Assert.All(n.Output[0].LinkedTo, user => Assert.True(n.X < user.ParentNode.X)));
    }

    [Theory]
    [InlineData("Door", true)]
    [InlineData("Other", false)] // not one constant
    public void ConstantByReference_OfAPureCallUsedTwice(string secondValue, bool collapses)
    {
        var key = Temp("Temp_name_Variable", PinType.Name);
        var end = Event("Start").ExecOutPin;
        var finds = new[] { "Door", secondValue }.Select(value =>
        {
            var find = Add(new K2Node_CallFunction("Map_Find", "/Script/Engine.BlueprintMapLibrary", [In("Key", PinType.Name), Out("Value", PinType.String)], null, true));
            find.Input[0].PinType.IsReference = true;
            var print = Print();
            Connect(Assign(end, key, value), print.ExecPin);
            Connect(key.VarPin, find.Input[0]);
            Connect(find.Output[0], print.Input[1]);
            end = print.ExecOutPin;
            return find;
        }).ToList();
        if (!collapses) Connect(finds[0].Output[0], _graph.Nodes.OfType<K2Node_CallFunction>().Last().Input[1]); // the second node uses both

        Collapse();

        Assert.Equal(!collapses, _graph.Nodes.Contains(key));
        if (!collapses) return;
        Assert.All(finds, f => Assert.Equal("Door", f.Input[0].Value));
        AssertClean();
    }

    [Fact]
    public void UnresolvedVariable_TakesItsTypeFromTheConnection()
    {
        // A variable of a class that isn't loaded: only its name is known.
        var get = Add(new K2Node_VariableGet(PropertyData.Unresolved("bIsDead", ""), "bIsDead", null, null) { NodeType = "K2Node_VariableGet" });
        GraphPin[] readers = [In("Condition", PinType.Wildcard), In("Other", PinType.Wildcard)];
        foreach (var reader in readers) Connect(get.VarPin, reader);
        Assert.Contains(BlueprintGraphTooltips.ForNode(get), l => l.Text.StartsWith("Type: unknown"));

        FunctionDecompiler.GiveType(readers[0], MakePinType(PinType.Wildcard)); // tells nothing
        Assert.Equal(PinType.Wildcard, get.VarPin.PinType.PinCategory);
        FunctionDecompiler.GiveType(readers[0], MakePinType(PinType.Bool));
        FunctionDecompiler.GiveType(readers[1], MakePinType(PinType.Int)); // the first one counts
        Assert.All([get.VarPin, ..readers], pin => Assert.Equal(PinType.Bool, pin.PinType.PinCategory));
        Assert.Contains(BlueprintGraphTooltips.ForNode(get), l => l.Text.StartsWith("Type: Boolean (from the connection"));

        // Real wildcards (macros, array functions) keep their type.
        var element = Out("Array Element", PinType.Wildcard);
        var input = In("Item", PinType.Wildcard);
        Connect(element, input);
        FunctionDecompiler.GiveType(input, MakePinType(PinType.Bool));
        Assert.Equal(PinType.Wildcard, input.PinType.PinCategory);
    }

    [Fact]
    public void Temporary_SetOnDifferentPaths_IsLeftAlone()
    {
        // true on one path, false on the other, read after they meet: there's no single value to put back.
        var temp = Temp("Temp_bool_Variable", PinType.Bool);
        var branch = Add(new K2Node_IfThenElse(In("Condition", PinType.Bool), null));
        Connect(Assign(Event("A").ExecOutPin, temp, "true"), branch.ExecPin);
        Connect(Assign(Event("B").ExecOutPin, temp, "false"), branch.ExecPin);
        Connect(temp.VarPin, branch.Input.First(p => p.PinName == "Condition"));

        Collapse();

        Assert.Equal(2, _graph.Nodes.OfType<K2Node_AssignmentStatement>().Count());
        Assert.Contains(temp, _graph.Nodes);
    }

    [Fact]
    public void SingleUseTemporaries_InARow_KeepTheFlowConnected()
    {
        var (start, print) = (Event("Start"), Print());
        var select = Add(new K2Node_Select(In("Index", PinType.Bool), [In("false", PinType.Name), In("true", PinType.Name)], null));
        var (a, b, c) = (Temp("Temp_name_A", PinType.Name), Temp("Temp_name_B", PinType.Name), Temp("Temp_name_C", PinType.Name));
        var end = Assign(start.ExecOutPin, a, "Value");
        end = Assign(end, b, a.VarPin); // passed on through two more
        end = Assign(end, c, b.VarPin);
        Connect(end, print.ExecPin);
        Connect(c.VarPin, select.Cases[0]);
        Connect(select.Output[0], print.Input[1]);

        NodeExpansions.ClearSingleUseTemps(_graph, message => Assert.Fail(message));

        Assert.Equal(print.ExecPin, start.ExecOutPin!.LinkedTo.Single());
        Assert.Equal(start.ExecOutPin, print.ExecPin!.LinkedTo.Single());
        Assert.Equal("Value", select.Cases[0].Value);
        Assert.Equal(3, _graph.Nodes.Count);
    }

    [Theory]
    [InlineData(false, true, true)]   // read by an ordinary input: someone placed it (editor sample 20)
    [InlineData(true, true, false)]   // by reference and set right before: the compiler's
    [InlineData(true, false, true)]   // by reference, but set earlier
    [InlineData(false, true, false, false)] // what the function takes by reference isn't known
    public void PlacedLocalVariable_Stays(bool byRef, bool justBefore, bool stays, bool isKnownFunction = true)
    {
        var (first, print, temp) = (Print(), Print(), Temp("Temp_int_Loop_Counter_Variable_3", PinType.String));
        if (isKnownFunction) print.FunctionFlags = EFunctionFlags.FUNC_Native;
        print.Input[1].PinType.IsReference = byRef;
        var end = Assign(Event("Start").ExecOutPin, temp, "Value");
        if (!justBefore)
        {
            Connect(end, first.ExecPin);
            end = first.ExecOutPin;
        }
        Connect(end, print.ExecPin);
        Connect(temp.VarPin, print.Input[1]);

        NodeExpansions.ClearSingleUseTemps(_graph, message => Assert.Fail(message));

        Assert.Equal(stays, _graph.Nodes.Contains(temp));
        Assert.Equal(stays ? 1 : 0, _graph.Nodes.OfType<K2Node_AssignmentStatement>().Count());
        Assert.Equal("Loop Counter", temp.Comment);
        Assert.Equal("Local String (Loop Counter)", BlueprintDecompiler.LocalVariableTitle(temp));
        Assert.Empty(LeftoverTemps.Loose(_graph.Nodes)); // no warning
    }

    [Theory]
    [InlineData("Add_IntInt", "IntProp", "++")]
    [InlineData("Subtract_IntInt", "IntProp", "--")]
    [InlineData("Add_IntInt", "Other", null)] // Other = IntProp + 1 isn't an increment
    public void Increment(string function, string target, string title)
    {
        var (start, print, temp) = (Event("Start"), Print(), Temp("Temp_int_Variable", PinType.Int));
        var op = Operator(function, Get("IntProp", PinType.Int), "1");
        var set = Add(new K2Node_VariableSet(Property(target, PinType.Int), In(target, PinType.Int), null, null));
        Connect(Assign(start.ExecOutPin, temp, op.Output[0]), set.ExecPin);
        Connect(temp.VarPin, set.ValuePin);
        Connect(temp.VarPin, print.Input[1]);
        Connect(set.ExecOutPin, print.ExecPin);

        Collapse();

        var macro = _graph.Nodes.OfType<K2Node_MacroInstance>().SingleOrDefault();
        Assert.Equal(title, macro?.Name);
        if (title == null) return;
        Assert.Equal("IntProp", ((K2Node_VariableGet) macro.Input[1].LinkedTo.Single().ParentNode).Property.Name);
        Assert.Equal(start.ExecOutPin, macro.Input[0].LinkedTo.Single());
        Assert.Equal(print.ExecPin, macro.Output[0].LinkedTo.Single());
        Assert.Equal(print.Input[1], macro.Output[1].LinkedTo.Single());
        AssertClean();
    }

    [Theory]
    [InlineData("Limit", true)]
    [InlineData("Other", false)] // the two branches compare with different variables
    public void CompareInt(string second, bool collapses)
    {
        var (start, more, equal) = (Event("Start"), Print(), Print());
        var less = Add(new K2Node_IfThenElse(In("Condition", PinType.Bool), null));
        var greater = Add(new K2Node_IfThenElse(In("Condition", PinType.Bool), null));
        Connect(start.ExecOutPin, less.ExecPin);
        Connect(Operator("Less_IntInt", Get("IntProp", PinType.Int), Get("Limit", PinType.Int)).Output[0], less.Input.First(p => p.PinName == "Condition"));
        Connect(Operator("Greater_IntInt", Get("IntProp", PinType.Int), Get(second, PinType.Int)).Output[0], greater.Input.First(p => p.PinName == "Condition"));
        Connect(less.Output.First(p => p.PinName == "else"), greater.ExecPin);
        Connect(greater.Output.First(p => p.PinName == "then"), more.ExecPin);
        Connect(greater.Output.First(p => p.PinName == "else"), equal.ExecPin);

        Collapse();

        var macro = _graph.Nodes.OfType<K2Node_MacroInstance>().SingleOrDefault();
        Assert.Equal(collapses, macro != null);
        if (macro == null) return;
        Assert.Equal([more.ExecPin, equal.ExecPin], macro.Output.SelectMany(p => p.LinkedTo)); // ">" then "=="; "<" has nothing
        Assert.Equal(2, _graph.Nodes.OfType<K2Node_VariableGet>().Count());
        AssertClean();
    }

    [Fact]
    public void DoOnce_WithOnlyResetWired()
    {
        var start = Event("Start");
        var end = Assign(start.ExecOutPin, Temp("Temp_bool_IsClosed_Variable_1", PinType.Bool), "false");
        Assign(end, Temp("Temp_bool_Has_Been_Initd_Variable_1", PinType.Bool), "true");

        Collapse();

        var macro = Assert.Single(_graph.Nodes.OfType<K2Node_MacroInstance>());
        Assert.Equal("Do Once", macro.Name);
        Assert.Equal(start.ExecOutPin, macro.Input.Single(p => p.PinName == "Reset").LinkedTo.Single());
        AssertClean();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // something else in the loop: not the compiler's
    public void ArrayAsTarget_IsOneCall(bool more)
    {
        var (start, after, index) = (Event("Start"), Print(), Temp("Temp_int_Variable", PinType.Int));
        K2Node_CallFunction Array(string function, params GraphPin[] pins)
        {
            var node = Add(new K2Node_CallFunction(function, "/Script/Engine.KismetArrayLibrary", [In("TargetArray", PinType.Object), .. pins], null, true));
            Connect(Get("Doors", PinType.Object), node.Input[0]);
            return node;
        }
        var branch = Add(new K2Node_IfThenElse(In("Condition", PinType.Bool), null));
        Connect(Assign(start.ExecOutPin, index, "0"), branch.ExecPin);
        Connect(Operator("Less_IntInt", index.VarPin, Array("Array_Length", Out("ReturnValue", PinType.Int)).Output[0]).Output[0], branch.Input.First(p => p.PinName == "Condition"));
        var get = Array("Array_Get", In("Index", PinType.Int), Out("Item", PinType.Object));
        Connect(index.VarPin, get.Input[1]);
        var open = Add(new K2Node_CallFunction("Open", "/Game/BP_Door.BP_Door_C", [In("Target", PinType.Object)], null, false));
        Connect(get.Output[0], open.Input.First(p => p.PinName == "Target"));
        Connect(branch.Output.First(p => p.PinName == "then"), open.ExecPin);
        var end = open.ExecOutPin;
        if (more)
        {
            var print = Print();
            Connect(end, print.ExecPin);
            end = print.ExecOutPin;
        }
        Connect(Assign(end, index, Operator("Add_IntInt", index.VarPin, "1").Output[0]), branch.ExecPin);
        Connect(branch.Output.First(p => p.PinName == "else"), after.ExecPin);

        Collapse();

        Assert.Equal(more, _graph.Nodes.Contains(branch));
        if (more) return;
        Assert.Equal((start.ExecOutPin, after.ExecPin), (open.ExecPin!.LinkedTo.Single(), open.ExecOutPin!.LinkedTo.Single()));
        Assert.Equal("Doors", ((K2Node_VariableGet) open.Input.First(p => p.PinName == "Target").LinkedTo.Single().ParentNode).Property.Name);
        Assert.Equal(4, _graph.Nodes.Count); // with one getter
        AssertClean();
    }

    [Fact]
    public void DoN_AroundADoOnce()
    {
        var (start, reset, print, counter) = (Event("Start"), Event("Reset"), Print(), Temp("Temp_int_Variable", PinType.Int));
        var sequence = Add(new K2Node_ExecutionSequence(2, null));
        Connect(start.ExecOutPin, sequence.ExecPin);
        var closed = In("Start Closed", PinType.Bool);
        closed.Value = "false";
        var once = Add(new K2Node_MacroInstance([In("execute", PinType.exec), closed], [Out("Completed", PinType.exec)], "Do Once", null));
        Connect(sequence.Output[0], once.Input[0]);
        var zero = Assign(once.Output[0], counter, "0").ParentNode;
        Connect(reset.ExecOutPin, zero.ExecPin);
        var branch = Add(new K2Node_IfThenElse(In("Condition", PinType.Bool), null));
        Connect(sequence.Output[1], branch.ExecPin);
        Connect(Operator("Less_IntInt", counter.VarPin, Get("Limit", PinType.Int)).Output[0], branch.Input.First(p => p.PinName == "Condition"));
        Connect(Assign(branch.Output.First(p => p.PinName == "then"), counter, Operator("Add_IntInt", counter.VarPin, "1").Output[0]), print.ExecPin);
        Connect(counter.VarPin, print.Input[1]);

        Collapse();

        var macro = Assert.Single(_graph.Nodes.OfType<K2Node_MacroInstance>());
        Assert.Equal("Do N", macro.Name);
        Assert.Equal([start.ExecOutPin, reset.ExecOutPin], new[] { "Enter", "Reset" }.Select(name => macro.Input.Single(p => p.PinName == name).LinkedTo.Single()));
        Assert.Equal("Limit", ((K2Node_VariableGet) macro.Input[1].LinkedTo.Single().ParentNode).Property.Name);
        Assert.Equal([print.ExecPin, print.Input[1]], macro.Output.Select(p => p.LinkedTo.Single()));
        AssertClean();
    }

    [Fact]
    public void AsyncLoadAsset_TakesInItsSequenceAndEvent()
    {
        var (start, then, completed) = (Event("Start"), Print(), Print());
        var sequence = Add(new K2Node_ExecutionSequence(2, null));
        Connect(start.ExecOutPin, sequence.ExecPin);
        var onLoaded = In("OnLoaded", PinType.Delegate);
        onLoaded.Value = $"OnLoaded_{Guid}";
        var asset = In("Asset", PinType.SoftObject);
        asset.Value = "/Game/Thing.Thing";
        var call = Add(new K2Node_CallFunction("LoadAsset", "/Script/Engine.KismetSystemLibrary", [asset, onLoaded], null, false));
        Connect(sequence.Output[0], call.ExecPin);
        Connect(sequence.Output[1], then.ExecPin);
        var loaded = Event($"OnLoaded_{Guid}", Out("Loaded", PinType.Object));
        var temp = Temp("Temp_object_Variable", PinType.Object);
        Connect(Assign(loaded.ExecOutPin, temp, loaded.Output[1]), completed.ExecPin);
        Connect(temp.VarPin, completed.Input[1]);

        Collapse();

        var node = Assert.Single(_graph.Nodes.OfType<K2Node_LoadAsset>());
        Assert.Equal(start.ExecOutPin, node.ExecPin!.LinkedTo.Single());
        Assert.Equal(then.ExecPin, node.ExecOutPin!.LinkedTo.Single());
        Assert.Equal(completed.ExecPin, node.Output.Single(p => p.PinName == "Completed").LinkedTo.Single());
        Assert.Equal(completed.Input[1], node.Output.Single(p => p.PinName == "Object").LinkedTo.Single());
        Assert.Equal("/Game/Thing.Thing", node.Input.Single(p => p.PinName == "Asset").Value);
        Assert.Equal(4, _graph.Nodes.Count); // Start, both prints, the node
        AssertClean();
    }

    [Fact]
    public void AsyncTask_TakesInItsBindingsAndEvents()
    {
        var (start, print) = (Event("Start"), Print());
        var proxy = Out("ReturnValue", PinType.Object);
        var factory = Add(new K2Node_CallFunction("CreateProxyObjectForPlayMontage", "/Script/AnimGraphRuntime.PlayMontageCallbackProxy", [In("PlayRate", PinType.Float), proxy], null, false));
        Connect(start.ExecOutPin, factory.ExecPin);
        var valid = Add(new K2Node_MacroInstance([In("Exec", PinType.exec), In("Input Object", PinType.Object)], [Out("Is Valid", PinType.exec), Out("Is Not Valid", PinType.exec)], "Is Valid", null));
        Connect(factory.ExecOutPin, valid.Input[0]);
        Connect(proxy, valid.Input[1]);
        var temp = Temp("Temp_name_Variable", PinType.Name);
        var end = valid.Output[0];
        foreach (var name in new[] { "OnCompleted", "OnInterrupted" })
        {
            var delegatePin = In("Event", PinType.Delegate);
            delegatePin.Value = $"{name}_{Guid}";
            var bind = Add(new K2Node_AddDelegate(new DelegateData { Name = name, ContextInputPin = In("Target", PinType.Object), Delegate = delegatePin }, null));
            Connect(proxy, bind.Input.First(p => p.PinName == "Target"));
            Connect(end, bind.ExecPin);
            end = bind.ExecOutPin;
            var evt = Event($"{name}_{Guid}", Out("NotifyName", PinType.Name));
            var after = Assign(evt.ExecOutPin, temp, evt.Output[1]);
            if (name == "OnInterrupted") Connect(after, print.ExecPin);
        }
        Connect(end, print.ExecPin);
        Connect(valid.Output[1], print.ExecPin);
        Connect(temp.VarPin, print.Input[1]);

        Collapse();

        var node = Assert.Single(_graph.Nodes.OfType<K2Node_AsyncTask>());
        Assert.Equal("Play Montage", node.Name);
        Assert.Equal(["then", "OnCompleted", "OnInterrupted", "NotifyName"], node.Output.Select(p => p.PinName));
        Assert.Equal(["then", "OnInterrupted", "NotifyName"], node.Output.Where(p => p.LinkedTo.Count == 1).Select(p => p.PinName));
        Assert.Equal(start.ExecOutPin, node.ExecPin!.LinkedTo.Single());
        Assert.Equal(3, _graph.Nodes.Count);
        AssertClean();
    }

    [Theory]
    [InlineData("Conv_StringToText", true, true)]
    [InlineData("Conv_StringToText", false, false)] // typed-in value: the user's own "To Text" node
    [InlineData("Conv_VectorToText", true, false)]  // the compiler never adds this one
    public void FormatText_TakesInTheCompilersConversions(string conversion, bool wired, bool takenIn)
    {
        var toText = Add(new K2Node_CallFunction(conversion, "/Script/Engine.KismetTextLibrary", [In("InValue", PinType.String), Out("ReturnValue", PinType.Text)], null, true));
        if (wired) Connect(Get("StringProp", PinType.String), toText.Input.First(p => p.PinName == "InValue"));
        var elements = new List<GraphPin>();
        foreach (var name in new[] { "who", "empty" })
        {
            var (argument, value) = (In("ArgumentName", PinType.Name), In("ArgumentValue", PinType.Text));
            argument.Value = name;
            var make = Add(new K2Node_MakeStruct("FormatArgumentData", [argument, value], null));
            if (name == "who") Connect(toText.Output.First(p => p.PinName == "ReturnValue"), value);
            elements.Add(In("", PinType.Struct));
            Connect(make.Output[0], elements[^1]);
        }
        var array = Add(new K2Node_MakeArray(elements, MakePinType(PinType.Struct), null));
        var format = Add(new K2Node_CallFunction("Format", "/Script/Engine.KismetTextLibrary", [In("InPattern", PinType.Text), In("InArgs", PinType.Struct), Out("ReturnValue", PinType.Text)], null, true));
        Connect(array.Output[0], format.Input.First(p => p.PinName == "InArgs"));

        Collapse();

        var node = Assert.Single(_graph.Nodes.OfType<K2Node_FormatText>());
        Assert.Equal(["who", "empty"], node.ArgumentNames);
        Assert.Equal(["Format", "who", "empty"], node.Input.Select(p => p.PinName));
        Assert.Equal(takenIn, node.Input[1].LinkedTo.Single().ParentNode is K2Node_VariableGet);
        Assert.Equal(takenIn ? PinType.String : PinType.Text, node.Input[1].PinType.PinCategory);
        Assert.Equal(PinType.Wildcard, node.Input[2].PinType.PinCategory);
        AssertClean();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // the result is used elsewhere too: not the shape the compiler makes
    public void GetDataTableRow_TakesInItsBranch(bool compilerShape)
    {
        var (start, found, notFound) = (Event("Start"), Print(), Print());
        var call = Add(new K2Node_CallFunction("GetDataTableRowFromName", "/Script/Engine.DataTableFunctionLibrary",
            [In("Table", PinType.Object), In("RowName", PinType.Name), Out("OutRow", PinType.Struct), Out("ReturnValue", PinType.Bool)], null, false));
        var branch = Add(new K2Node_IfThenElse(In("Condition", PinType.Bool), null));
        Connect(start.ExecOutPin, call.ExecPin);
        Connect(call.ExecOutPin, branch.ExecPin);
        Connect(call.Output.First(p => p.PinName == "ReturnValue"), branch.Input.First(p => p.PinName == "Condition"));
        if (!compilerShape) Connect(call.Output.First(p => p.PinName == "ReturnValue"), found.Input[1]);
        Connect(branch.Output.First(p => p.PinName == "then"), found.ExecPin);
        Connect(branch.Output.First(p => p.PinName == "else"), notFound.ExecPin);

        Collapse();

        AssertClean();
        if (!compilerShape)
        {
            Assert.Empty(_graph.Nodes.OfType<K2Node_GetDataTableRow>());
            return;
        }
        var node = Assert.Single(_graph.Nodes.OfType<K2Node_GetDataTableRow>());
        Assert.Equal(["execute", "DataTable", "RowName"], node.Input.Select(p => p.PinName));
        Assert.Equal(["then", "RowNotFound", "ReturnValue"], node.Output.Select(p => p.PinName));
        Assert.Equal(start.ExecOutPin, node.ExecPin!.LinkedTo.Single());
        Assert.Equal(found.ExecPin, node.Output[0].LinkedTo.Single());
        Assert.Equal(notFound.ExecPin, node.Output[1].LinkedTo.Single());
        Assert.Equal(4, _graph.Nodes.Count);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)] // an output keeps its value if the cast fails
    [InlineData(false, true, false)] // nothing happens if the cast fails: someone placed the cast
    public void Message_TakesInItsCastAndDefaults(bool samePlace, bool allReset, bool folds)
    {
        const string type = "/Game/BPI_Test.BPI_Test_C";
        var (start, next) = (Event("Start"), Print());
        var cast = Add(new K2Node_DynamicCast(In("Object", PinType.Object), Out("As", PinType.Interface), "BPI_Test_C", null, true) { ClassPath = type });
        var call = Add(new K2Node_CallFunction("Get Speed", type, [In("Target", PinType.Interface), In("Mode", PinType.Int), Out("Speed (No Wind)", PinType.Float), Out("List", PinType.Int)], null, false));
        Connect(start.ExecOutPin, cast.ExecPin);
        Connect(Get("Other", PinType.Object), cast.ObjectPin);
        Connect(cast.ExecOutPin, call.ExecPin);
        Connect(cast.AsObjectPin, call.Input[1]);
        call.Input[2].Value = "3";
        Connect(call.ExecOutPin, next.ExecPin);

        var speed = Add(new K2Node_VariableSet(Property("CallFunc_Get_Speed_Speed__No_Wind__1", PinType.Float), In("CallFunc_Get_Speed_Speed__No_Wind__1", PinType.Float), null, null));
        var clear = Add(new K2Node_CallArrayFunction("Array_Clear", "/Script/Engine.KismetArrayLibrary", [In("TargetArray", PinType.Int)], null, false));
        Connect(Get("CallFunc_Get_Speed_List_1", PinType.Int), clear.Input[1]);
        Connect(cast.ExecFailedPin, speed.ExecPin);
        var end = speed.ExecOutPin;
        if (allReset)
        {
            Connect(end, clear.ExecPin);
            end = clear.ExecOutPin;
        }
        if (samePlace) Connect(end, next.ExecPin);

        Collapse();

        AssertClean();
        if (!folds)
        {
            Assert.Empty(_graph.Nodes.OfType<K2Node_Message>());
            Assert.Contains(cast, _graph.Nodes);
            return;
        }
        var message = Assert.Single(_graph.Nodes.OfType<K2Node_Message>());
        Assert.Equal(("Get Speed", type), (message.FunctionName, message.OuterName));
        Assert.Equal(["execute", "Target", "Mode"], message.Input.Select(p => p.PinName));
        Assert.Equal(["then", "Speed (No Wind)", "List"], message.Output.Select(p => p.PinName));
        Assert.Equal("Other", ((K2Node_VariableGet) message.Input[1].LinkedTo.Single().ParentNode).Property.Name);
        Assert.Equal(PinType.Object, message.Input[1].PinType.PinCategory);
        Assert.Equal("3", message.Input[2].Value);
        Assert.Equal(start.ExecOutPin, message.ExecPin!.LinkedTo.Single());
        Assert.Equal(next.ExecPin, message.ExecOutPin!.LinkedTo.Single());
        Assert.Equal(4, _graph.Nodes.Count); // start, Other, message, next
    }

    [Theory]
    [InlineData("AddComponent", false)]
    [InlineData("AddComponentByClass", false)]
    [InlineData("AddComponent", true)] // something else before it's finished: not the compiler's
    public void AddComponent_TakesInItsExposedVariables(string function, bool more)
    {
        const string system = "/Script/Engine.KismetSystemLibrary";
        K2Node_CallFunction Call(string name, string outer, params GraphPin[] pins) => Add(new K2Node_CallFunction(name, outer, [.. pins], null, false));

        var (start, after) = (Event("Start"), Print());
        var (placed, offset) = (Temp("Temp_struct_Variable", PinType.Transform), Temp("Temp_struct_Variable_1", PinType.Struct));
        var byClass = function == "AddComponentByClass";
        var add = Call(function, "/Script/Engine.Actor", [In(byClass ? "Class" : "TemplateName", byClass ? PinType.Class : PinType.Name), In("bManualAttachment", PinType.Bool),
            In("RelativeTransform", PinType.Transform), .. byClass ? Array.Empty<GraphPin>() : [In("ComponentTemplateContext", PinType.Object)], In("bDeferredFinish", PinType.Bool), Out("ReturnValue", PinType.Object)]);
        add.Input.First(p => p.PinName == "bDeferredFinish").Value = "true";
        var result = add.Output.Last();
        var type = result.PinType;
        type.PinSubCategoryObject = "/Game/BP_Light.BP_Light_C";
        result.PinType = type;

        Connect(Assign(start.ExecOutPin, placed, "here"), add.ExecPin);
        Connect(placed.VarPin, add.Input.First(p => p.PinName == "RelativeTransform"));
        var end = add.ExecOutPin;
        // One value from a variable, one constant through a temporary.
        var owner = Call("SetObjectPropertyByName", system, In("Object", PinType.Object), In("PropertyName", PinType.Name), In("Value", PinType.Object));
        Connect(end, owner.ExecPin);
        owner.Input[2].Value = "Target"; // as the node's own pin for the actor
        Connect(Get("Door", PinType.Object), owner.Input[3]);
        var size = Call("SetStructurePropertyByName", system, In("Object", PinType.Object), In("PropertyName", PinType.Name), In("Value", PinType.Struct));
        Connect(Assign(owner.ExecOutPin, offset, "(X=1)"), size.ExecPin);
        size.Input[2].Value = "Offset";
        Connect(offset.VarPin, size.Input[3]);
        end = size.ExecOutPin;
        if (more)
        {
            var print = Print();
            Connect(end, print.ExecPin);
            end = print.ExecOutPin;
        }
        var finish = Call("FinishAddComponent", "/Script/Engine.Actor", In("Component", PinType.Object), In("bManualAttachment", PinType.Bool), In("RelativeTransform", PinType.Transform));
        Connect(Assign(end, placed, "here"), finish.ExecPin);
        Connect(placed.VarPin, finish.Input[3]);
        foreach (var pin in new[] { owner.Input[1], size.Input[1], finish.Input[1], after.Input[1] }) Connect(result, pin);
        Connect(finish.ExecOutPin, after.ExecPin);

        Collapse();

        Assert.Equal(more, _graph.Nodes.Contains(finish));
        if (more) return;
        var node = Assert.Single(_graph.Nodes.OfType<K2Node_AddComponent>());
        Assert.Equal("Add BP_Light_C", node.Name);
        Assert.Equal([byClass ? "Class" : "TemplateName", "bManualAttachment", "RelativeTransform", .. byClass ? Array.Empty<string>() : ["ComponentTemplateContext", "bDeferredFinish"], "Target", "Offset"], node.Input.Skip(1).Select(p => p.PinName));
        Assert.Equal("here", node.Input.First(p => p.PinName == "RelativeTransform").Value);
        Assert.Equal("Door", ((K2Node_VariableGet) node.Input.First(p => p.PinName == "Target").LinkedTo.Single().ParentNode).Property.Name);
        Assert.Equal("(X=1)", node.Input.Last().Value);
        Assert.Equal((start.ExecOutPin, after.ExecPin), (node.ExecPin!.LinkedTo.Single(), node.ExecOutPin!.LinkedTo.Single()));
        Assert.Equal(after.Input[1], node.Output.Last().LinkedTo.Single());
        Assert.Equal(4, _graph.Nodes.Count); // start, the getter, Add, after
        AssertClean();

        // A plain call would look for a template that isn't there after pasting.
        var text = Copy(node).Text;
        Assert.Contains(byClass ? "Class=/Script/BlueprintGraph.K2Node_AddComponentByClass " : "Class=/Script/BlueprintGraph.K2Node_AddComponent ", text);
        Assert.Contains("PinName=\"Target\"", text);
        Assert.DoesNotContain("PinName=\"self\"", text);
        Assert.Equal(!byClass, text.Contains("TemplateType=\"/Script/Engine.BlueprintGeneratedClass'/Game/BP_Light.BP_Light_C'\""));
    }

    [Fact]
    public void AddComponent_BeforeItCouldBeDeferred()
    {
        Add(new K2Node_CallFunction("AddComponent", "/Script/Engine.Actor", [In("TemplateName", PinType.Name), In("bManualAttachment", PinType.Bool), In("RelativeTransform", PinType.Transform), Out("ReturnValue", PinType.Object)], null, false));
        Collapse();
        Assert.IsType<K2Node_AddComponent>(Assert.Single(_graph.Nodes));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // the calls are for another object than the variable: someone placed them
    public void SettingAReplicatedVariable_IsOneNode(bool sameTarget)
    {
        K2Node_CallFunction Call(string name, string outer) => Add(new K2Node_CallFunction(name, outer, [In("Target", PinType.Object)], null, false));
        var (start, after) = (Event("Start"), Print());
        var property = Property("Health", PinType.Int);
        (property.Flags, property.RepNotifyFunction) = (EPropertyFlags.Net | EPropertyFlags.RepNotify, "OnRep_Health");
        var set = Add(new K2Node_VariableSet(property, In("Health", PinType.Int), In("Target", PinType.Object), null));
        var (flush, notify) = (Call("FlushNetDormancy", "/Script/Engine.Actor"), Call("OnRep_Health", "/Game/BP_Door.BP_Door_C"));
        var dirty = Call("MarkPropertyDirtyFromRepIndex", "/Script/Engine.NetPushModelHelpers");
        BPNode[] row = [start, flush, set, dirty, notify, after];
        foreach (var (node, next) in row.Zip(row.Skip(1))) Connect(node.ExecOutPin, next.ExecPin);
        // Each has its own getter for the target.
        foreach (var node in new BPNode[] { flush, set, dirty, notify })
            Connect(Get(node == set && !sameTarget ? "OtherDoor" : "Door", PinType.Object), node.Input.First(p => p.PinName == "Target"));

        Collapse();

        HashSet<BPNode> expected = sameTarget ? [start, set, after] : [start, flush, set, notify, after];
        Assert.Equal(expected, _graph.Nodes.Where(n => n is not K2Node_VariableGet).ToHashSet());
        Assert.Equal(sameTarget ? "SET w/ Notify" : "SET", set.Name);
        Assert.Equal("OnRep_Health", BlueprintNavigation.LinkOf(set, null)?.Function);
        Assert.Equal(sameTarget ? start.ExecOutPin : flush.ExecOutPin, set.ExecPin.LinkedTo.Single());
        Assert.Equal(sameTarget ? after.ExecPin : notify.ExecPin, set.ExecOutPin.LinkedTo.Single());
        AssertClean();
    }

    [Theory]
    [InlineData("/Script/Engine.Texture", true)] // the class the reference is for: part of the node
    [InlineData("/Script/Engine.Texture2D", false)] // someone's own cast
    public void ResolveSoftReference_TakesInItsCast(string castTo, bool takenIn)
    {
        GraphPin Typed(GraphPin pin, string path)
        {
            pin.PinType = pin.PinType with { PinSubCategoryObject = path };
            return pin;
        }
        var source = Typed(Get("Icon", PinType.SoftObject), "/Script/Engine.Texture");
        var call = Add(new K2Node_CallFunction("Conv_SoftObjectReferenceToObject", "/Script/Engine.KismetSystemLibrary", [In("SoftObject", PinType.SoftObject), Out("ReturnValue", PinType.Object)], null, true));
        var cast = Add(new K2Node_DynamicCast(In("Object", PinType.Object), Out("As", PinType.Object), "Texture", null) { Pure = true });
        (cast.ExecPin, cast.ExecOutPin, cast.ExecFailedPin) = (null, null, null);
        foreach (var pins in new[] { cast.Input, cast.Output }) pins.RemoveAll(p => p.PinType.PinCategory == PinType.exec);
        Typed(cast.AsObjectPin, castTo);
        var user = Print();
        Connect(source, call.Input[0]);
        Connect(call.Output[0], cast.ObjectPin);
        Connect(cast.AsObjectPin, user.Input[1]);

        Collapse();

        var node = Assert.Single(_graph.Nodes.OfType<K2Node_ConvertAsset>());
        Assert.Equal(!takenIn, _graph.Nodes.Contains(cast));
        Assert.Equal(takenIn ? user.Input[1] : cast.ObjectPin, node.Output.Single().LinkedTo.Single());
        Assert.Equal(("Output", "/Script/Engine.Texture"), (node.Output.Single().PinName, node.Output.Single().PinType.PinSubCategoryObject));
        AssertClean();
    }

    /// <summary>The editor drops a plain call of a function that only the compiler calls, with its wires, and says nothing.</summary>
    [Theory]
    [InlineData("Ease", "/Script/Engine.KismetMathLibrary", "K2Node_EaseFunction")]
    [InlineData("GetWorldSubsystem", "/Script/Engine.SubsystemBlueprintLibrary", "K2Node_GetSubsystem")]
    [InlineData("GetRelevantAnimTimeRemaining", "/Script/Engine.AnimInstance", null)]
    [InlineData("FinishAddComponent", "/Script/Engine.Actor", null)]
    [InlineData("GetAnimInstance", "/Script/Engine.SkeletalMeshComponent", "K2Node_CallFunction")]
    [InlineData("SomeCppFunction", "/Script/Game.Thing", null, false)]
    public void Copy_OnlyWritesCallsTheEditorTakes(string function, string owner, string nodeClass, bool isCallable = true)
    {
        var call = new K2Node_CallFunction(function, owner, [Out("ReturnValue", PinType.Object)], null, true) { FunctionFlags = isCallable ? EFunctionFlags.FUNC_BlueprintCallable : EFunctionFlags.FUNC_Native };
        var result = Copy(call);
        Assert.Equal(nodeClass == null ? 1 : 0, result.Skipped.Count);
        if (nodeClass != null) Assert.Contains($"Class=/Script/BlueprintGraph.{nodeClass} ", result.Text);
    }

    [Fact]
    public void Copy_ParentCall_NamesTheParent()
    {
        var text = Copy(new K2Node_CallParentFunction("ReceiveBeginPlay", "/Script/Engine.Actor", [], null, false) { FunctionFlags = EFunctionFlags.FUNC_Event }).Text;
        Assert.Contains("Class=/Script/BlueprintGraph.K2Node_CallParentFunction ", text);
        Assert.Contains("FunctionReference=(MemberParent=\"/Script/CoreUObject.Class'/Script/Engine.Actor'\",MemberName=\"ReceiveBeginPlay\")", text);
    }

    private static BlueprintClipboardResult Copy(BPNode node) => BlueprintClipboardExporter.Export([node],
        new BlueprintClipboardContext { Format = new BlueprintClipboardFormat(CUE4Parse.UE4.Versions.EGame.GAME_UE5_6), PackagePath = "/Game/BP_Door", GraphName = "EventGraph" });

    private void Collapse()
    {
        NodeExpansions.Collapse(_graph, message => Assert.Fail(message));
        NodeExpansions.ClearSingleUseTemps(_graph, message => Assert.Fail(message));
    }

    /// <summary>No temporaries left, and every link is two-way between nodes that are still in the graph.</summary>
    private void AssertClean()
    {
        Assert.DoesNotContain(_graph.Nodes, n => n is K2Node_TemporaryVariable or K2Node_AssignmentStatement);
        foreach (var pin in _graph.Nodes.SelectMany(n => n.Input.Concat(n.Output)))
        foreach (var other in pin.LinkedTo)
        {
            Assert.Contains(other.ParentNode, _graph.Nodes);
            Assert.Contains(pin, other.LinkedTo);
        }
    }

    private T Add<T>(T node) where T : BPNode
    {
        _graph.AddNode(node);
        return node;
    }

    private static GraphPin In(string name, PinType type) => new(name, EEdGraphPinDirection.EGPD_Input, MakePinType(type));
    private static GraphPin Out(string name, PinType type) => new(name, EEdGraphPinDirection.EGPD_Output, MakePinType(type));

    private static PropertyData Property(string name, PinType type)
    {
        var property = (PropertyData) System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(PropertyData));
        (property.Name, property.PinType) = (name, MakePinType(type));
        return property;
    }

    private K2Node_Event Event(string name, params GraphPin[] parms) => Add(new K2Node_Event(name, parms.ToList(), null));
    private K2Node_CallFunction Print() => Add(new K2Node_CallFunction("PrintString", "/Script/Engine.KismetSystemLibrary", [In("InString", PinType.String)], null, false));
    private K2Node_TemporaryVariable Temp(string name, PinType type) => Add(new K2Node_TemporaryVariable(Property(name, type), null));
    private GraphPin Get(string name, PinType type) => Add(new K2Node_VariableGet(Property(name, type), name, null, null)).VarPin;

    private K2Node_PromotableOperator Operator(string function, GraphPin a, object b)
    {
        var op = Add(new K2Node_PromotableOperator(function, [In("A", PinType.Int), In("B", PinType.Int), Out("ReturnValue", PinType.Bool)], null));
        Connect(a, op.Input[0]);
        if (b is GraphPin pin) Connect(pin, op.Input[1]);
        else op.Input[1].Value = (string) b;
        return op;
    }

    /// <summary>Adds "temp = value" after an exec pin and returns the assignment's exec output.</summary>
    private GraphPin Assign(GraphPin after, K2Node_TemporaryVariable temp, object value)
    {
        var assign = Add(new K2Node_AssignmentStatement(In("Variable", temp.VarPin.PinType.PinCategory), In("Value", temp.VarPin.PinType.PinCategory), null));
        Connect(after, assign.ExecPin);
        Connect(temp.VarPin, assign.VariablePin);
        if (value is GraphPin pin) Connect(pin, assign.ValuePin);
        else assign.ValuePin.Value = (string) value;
        return assign.ExecOutPin;
    }
}
