using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.IO;

namespace Vivid3D.World
{
    public class ConversationNode
    {
        public string ShortText { get; set; } = "New Node";
        public string LongText { get; set; } = "";
        public float Duration { get; set; } = 3.0f;
        public float AudioDuration { get; set; } = 3.0f;
        public string AudioPath { get; set; } = "";
        /// <summary>Optional portrait/image shown on the ConversationUI SpeakerImage widget.</summary>
        public string SpeakerImagePath { get; set; } = "";
        /// <summary>
        /// Optional scene node (by name) that is speaking this line: the actor in the world. While the node is
        /// active, <see cref="ConversationRuntime.SpeakerActor"/> is that node, so a game can mark who is talking (a
        /// ring round a ship, a camera cut) without any change to the conversation code. Empty = no actor.
        /// </summary>
        public string ActorNode { get; set; } = "";
        /// <summary>Optional .event started when this node becomes active.</summary>
        public string PreEvent { get; set; } = "";
        /// <summary>Optional .event started when leaving this node (reply click or continue/end).</summary>
        public string PostEvent { get; set; } = "";
        public List<ConversationNode> Choices { get; set; } = new List<ConversationNode>();

        // For UI expansion state
        [JsonIgnore]
        public bool IsExpanded { get; set; } = true;

        public ConversationNode() { }
        
        public ConversationNode(string shortText, string longText = "")
        {
            ShortText = shortText;
            LongText = longText;
        }
    }

    public class Conversation
    {
        public string ConversationID { get; set; } = "new_conversation";
        public ConversationNode RootNode { get; set; }

        public Conversation()
        {
            RootNode = new ConversationNode("Start", "Greeting or initial text.");
        }

        public void Save(string path)
        {
            var options = new JsonSerializerOptions { WriteIndented = true };
            string json = JsonSerializer.Serialize(this, options);
            File.WriteAllText(path, json);
        }

        public static Conversation? Load(string json)
        {
            try
            {
                return JsonSerializer.Deserialize<Conversation>(json);
            }
            catch
            {
                return null;
            }
        }
    }
}
