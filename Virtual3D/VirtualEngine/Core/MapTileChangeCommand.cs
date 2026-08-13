using System.Collections.Generic;
using Virtual3D.World;

namespace Virtual3D.Core
{
    public class MapTileChangeCommand : ICommand
    {
        private readonly GameMap _map;
        private readonly List<(int x, int y, int z, GameTile? oldTile, GameTile? newTile)> _changes;

        public string Description => $"Edit {_changes.Count} tiles on {_map.Name}";

        public MapTileChangeCommand(GameMap map, List<(int x, int y, int z, GameTile? oldTile, GameTile? newTile)> changes)
        {
            _map = map;
            _changes = changes;
        }

        public void Execute()
        {
            foreach (var c in _changes)
            {
                _map.SetTile(c.Item1, c.Item2, c.Item3, (GameTile?)c.Item5);
            }
        }

        public void Undo()
        {
            foreach (var c in _changes)
            {
                _map.SetTile(c.Item1, c.Item2, c.Item3, (GameTile?)c.Item4);
            }
        }
    }
}
