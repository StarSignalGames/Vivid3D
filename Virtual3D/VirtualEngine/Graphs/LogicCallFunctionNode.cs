using System;
using System.Collections.Generic;
using Virtual3D.UI;
using OpenTK.Mathematics;

namespace Virtual3D.Graphs
{
    /// <summary>
    /// A node that acts as a proxy for calling a function defined in a library graph.
    /// </summary>
    [Node("Call Library Function")]
    [NodeCategory("Logic")]
    public class LogicCallFunctionNode : LogicNode
    {
        public string LibraryName { get; set; } = "";
        public string FunctionName { get; set; } = "";

        public string FullName
        {
            get => $"{LibraryName}.{FunctionName}";
            set
            {
                var parts = value.Split('.');
                if (parts.Length >= 2)
                {
                    LibraryName = parts[0];
                    FunctionName = parts[1];
                }
                else
                {
                    FunctionName = value;
                }
                Name = value;
            }
        }
        
        private string _dynamicData = "";
        public string DynamicData 
        { 
            get => _dynamicData;
            set
            {
                if (_dynamicData != value)
                {
                    _dynamicData = value;
                    RestoreFromDynamicData(value);
                }
            }
        }

        public Guid TargetEntryNodeId { get; set; } = Guid.Empty;

        public LogicCallFunctionNode() : base("Call Function", "Calls a function from a library graph.")
        {
            // Default pins
            Inputs.Add(new EditorPin(this, "In", PinType.Flow, PinDirection.Input));
            Outputs.Add(new EditorPin(this, "Out", PinType.Flow, PinDirection.Output));
        }

        public void SetFromDynamicData(string data)
        {
            DynamicData = data;
        }

        private void RestoreFromDynamicData(string data)
        {
            if (string.IsNullOrWhiteSpace(data)) return;

            // Expected format: "LibName:FuncName:EntryGuid:Param1:Type,Param2:Type"
            // Split into 4 parts max to prevent parameter colons from breaking metadata
            var parts = data.Split(':', 4);
            if (parts.Length >= 2)
            {
                FullName = $"{parts[0]}.{parts[1]}";
                Description = $"Calls the function {FullName}";
            }
            if (parts.Length >= 3)
            {
                if (Guid.TryParse(parts[2], out var guid))
                {
                    TargetEntryNodeId = guid;
                }
            }
            if (parts.Length >= 4)
            {
                UpdateDynamicPins(parts[3]);
            }
        }

        private void UpdateDynamicPins(string parameters)
        {
            // Clear existing data inputs only (keep flow in/out)
            Inputs.RemoveAll(p => p.Type != PinType.Flow);

            float minWidth = 180;
            float maxLabelWidth = 0;

            if (!string.IsNullOrWhiteSpace(parameters))
            {
                var items = parameters.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var item in items)
                {
                    var sub = item.Trim().Split(':');
                    string pName = sub[0].Trim();
                    PinType pType = PinType.Float;

                    if (sub.Length > 1)
                    {
                        Enum.TryParse(sub[1].Trim(), true, out pType);
                    }

                    AddInput(pName, pType);

                    // Estimate width: ~8 pixels per char + padding
                    float estimatedWidth = (pName.Length + pType.ToString().Length) * 8 + 40;
                    if (estimatedWidth > maxLabelWidth) maxLabelWidth = estimatedWidth;
                }
            }

            // Update node size
            float finalWidth = Math.Max(minWidth, maxLabelWidth + 60); 
            float finalHeight = 60 + (Outputs.Count + Inputs.Count) * 22;
            Size = new Vector2(finalWidth, finalHeight);

            TriggerPinsChanged();
        }

        public override EditorPin? Execute(LogicContext context)
        {
            // 1. Retrieve the library graph
            var libGraph = LogicLibraryManager.GetLibrary(LibraryName);
            if (libGraph != null)
            {
                // 2. Find the entry node in the library
                var entryNode = libGraph.Nodes.Find(n => n.Id == TargetEntryNodeId) as LogicNode;
                if (entryNode != null)
                {
                    // 2.5 Initialize library variables in the context
                    foreach (var libVar in libGraph.Variables)
                    {
                        if (!context.Variables.ContainsKey(libVar.Name))
                        {
                            context.Variables[libVar.Name] = libVar.DefaultValue;
                        }
                    }

                    // 2.6 Inject parameter values from CALLER pins into the context
                    foreach (var pin in Inputs)
                    {
                        if (pin.Type != PinType.Flow)
                        {
                            context.Variables[pin.Name] = GetInputValue(pin, context)!;
                        }
                    }

                    // 3. Execute the library stream
                    LogicNode.ExecuteStream(entryNode, context);
                }
                else
                {
                    Console.WriteLine($"[Logic] Warning: Could not find entry node {TargetEntryNodeId} in library {LibraryName}");
                }
            }
            else
            {
                Console.WriteLine($"[Logic] Warning: Library graph {LibraryName} is not loaded.");
            }
            
            // 4. Resume local flow
            return Outputs.Find(p => p.Name == "Out");
        }
    }
}
