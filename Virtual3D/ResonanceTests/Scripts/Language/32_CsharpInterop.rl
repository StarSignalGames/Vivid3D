module Demo
import Node
# CsReflectBridge wires GraphNode/GameComponent members onto RlObject.Host.
# Full host get/set/invoke tests live in section 4 (Host / Bridge).
# This Language entry still proves Node packs load and GameNode constructs.
func main()
    mut n = new GameNode()
    print("CsharpInterop: GameNode ready; use Host section for Position/Move bridge")
    return 1
end
