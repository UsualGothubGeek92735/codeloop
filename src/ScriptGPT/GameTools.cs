using System.Text;

namespace ScriptGPT;

/// <summary>
/// Small stateful games the agent can play in conversation: tic-tac-toe
/// (against the user) and 2048 (solo).
/// </summary>
public static class GameTools
{
    private static string _active = "";
    private static readonly char[] TicTacToe = { '1', '2', '3', '4', '5', '6', '7', '8', '9' };
    private static char _turn = 'X';
    private static bool _finishedTtt;
    private static readonly int[,] Board2048 = new int[4, 4];
    private static int _score2048;
    private static bool _finished2048;

    public static IEnumerable<Tool> Build() => new[]
    {
        new Tool(
            "game_start",
            "Start a game. Supported: tic-tac-toe, 2048.",
            new Dictionary<string, string> { ["game"] = "str" },
            Start),
        new Tool(
            "game_move",
            "Make a move in the active game. tic-tac-toe: move=cell 1-9 and optional player=X|O. 2048: move=up|down|left|right.",
            new Dictionary<string, string> { ["move"] = "str", ["player"] = "str | null" },
            Move),
    };

    private static string Start(ToolArgs args)
    {
        var game = args.RequireString("game").Trim().ToLowerInvariant();
        if (game is "tic-tac-toe" or "tictactoe" or "ttt")
        {
            for (var index = 0; index < 9; index++)
                TicTacToe[index] = (char)('1' + index);
            _turn = 'X';
            _finishedTtt = false;
            _active = "ttt";
            return "Tic-tac-toe started. X moves first.\n" + RenderTtt();
        }
        if (game == "2048")
        {
            Array.Clear(Board2048);
            _score2048 = 0;
            _finished2048 = false;
            _active = "2048";
            AddTile2048();
            AddTile2048();
            return "2048 started.\n" + Render2048();
        }
        throw new ToolException("Unknown game. Use tic-tac-toe or 2048.");
    }

    private static string Move(ToolArgs args)
    {
        return _active switch
        {
            "ttt" => MoveTtt(args),
            "2048" => Move2048(args),
            _ => throw new ToolException("No game is active. Call game_start first."),
        };
    }

    private static string MoveTtt(ToolArgs args)
    {
        if (_finishedTtt)
            return "The game is over. Call game_start to play again.\n" + RenderTtt();
        if (!int.TryParse(args.RequireString("move").Trim(), out var cell) || cell is < 1 or > 9)
            throw new ToolException("move must be a cell number from 1 to 9.");
        var playerText = (args.GetString("player") ?? _turn.ToString()).Trim().ToUpperInvariant();
        var player = playerText.Length > 0 ? playerText[0] : _turn;
        if (player is not ('X' or 'O'))
            throw new ToolException("player must be X or O.");
        if (player != _turn)
            throw new ToolException($"It is {_turn}'s turn.");
        var index = cell - 1;
        if (TicTacToe[index] is 'X' or 'O')
            throw new ToolException("That cell is already taken.");

        TicTacToe[index] = player;
        var winner = WinnerTtt();
        if (winner != '\0')
        {
            _finishedTtt = true;
            return RenderTtt() + $"\n{winner} wins!";
        }
        if (TicTacToe.All(cellValue => cellValue is 'X' or 'O'))
        {
            _finishedTtt = true;
            return RenderTtt() + "\nIt's a draw.";
        }
        _turn = _turn == 'X' ? 'O' : 'X';
        return RenderTtt() + $"\n{_turn} to move.";
    }

    private static char WinnerTtt()
    {
        int[][] lines =
        {
            new[] { 0, 1, 2 }, new[] { 3, 4, 5 }, new[] { 6, 7, 8 },
            new[] { 0, 3, 6 }, new[] { 1, 4, 7 }, new[] { 2, 5, 8 },
            new[] { 0, 4, 8 }, new[] { 2, 4, 6 },
        };
        foreach (var line in lines)
        {
            if (TicTacToe[line[0]] == TicTacToe[line[1]] &&
                TicTacToe[line[1]] == TicTacToe[line[2]] &&
                TicTacToe[line[0]] is 'X' or 'O')
                return TicTacToe[line[0]];
        }
        return '\0';
    }

    private static string RenderTtt()
    {
        var text = new StringBuilder();
        for (var row = 0; row < 3; row++)
        {
            text.AppendLine($" {TicTacToe[row * 3]} | {TicTacToe[row * 3 + 1]} | {TicTacToe[row * 3 + 2]} ");
            if (row < 2)
                text.AppendLine("---+---+---");
        }
        return text.ToString().TrimEnd();
    }

    private static string Move2048(ToolArgs args)
    {
        if (_finished2048)
            return "Game over. Call game_start to play again.\n" + Render2048();
        var direction = args.RequireString("move").Trim().ToLowerInvariant();
        var (dr, dc) = direction switch
        {
            "up" => (-1, 0),
            "down" => (1, 0),
            "left" => (0, -1),
            "right" => (0, 1),
            _ => throw new ToolException("move must be up, down, left or right."),
        };
        if (!Slide(dr, dc))
            return Render2048() + "\nNo tiles moved; try another direction.";
        AddTile2048();
        _finished2048 = !CanMove2048();
        return Render2048() + (_finished2048 ? "\nGame over!" : "");
    }

    private static bool Slide(int dr, int dc)
    {
        var moved = false;
        var merged = new bool[4, 4];
        var rows = Enumerable.Range(0, 4).ToList();
        var columns = Enumerable.Range(0, 4).ToList();
        if (dr > 0) rows.Reverse();
        if (dc > 0) columns.Reverse();

        foreach (var row in rows)
        {
            foreach (var column in columns)
            {
                if (Board2048[row, column] == 0)
                    continue;
                var currentRow = row;
                var currentColumn = column;
                while (true)
                {
                    var nextRow = currentRow + dr;
                    var nextColumn = currentColumn + dc;
                    if (nextRow is < 0 or > 3 || nextColumn is < 0 or > 3)
                        break;
                    if (Board2048[nextRow, nextColumn] == 0)
                    {
                        Board2048[nextRow, nextColumn] = Board2048[currentRow, currentColumn];
                        Board2048[currentRow, currentColumn] = 0;
                        currentRow = nextRow;
                        currentColumn = nextColumn;
                        moved = true;
                    }
                    else if (Board2048[nextRow, nextColumn] == Board2048[currentRow, currentColumn] &&
                             !merged[nextRow, nextColumn])
                    {
                        Board2048[nextRow, nextColumn] *= 2;
                        _score2048 += Board2048[nextRow, nextColumn];
                        Board2048[currentRow, currentColumn] = 0;
                        merged[nextRow, nextColumn] = true;
                        moved = true;
                        break;
                    }
                    else
                    {
                        break;
                    }
                }
            }
        }
        return moved;
    }

    private static void AddTile2048()
    {
        var empty = new List<(int Row, int Column)>();
        for (var row = 0; row < 4; row++)
            for (var column = 0; column < 4; column++)
                if (Board2048[row, column] == 0)
                    empty.Add((row, column));
        if (empty.Count == 0)
            return;
        var (r, c) = empty[Random.Shared.Next(empty.Count)];
        Board2048[r, c] = Random.Shared.Next(10) == 0 ? 4 : 2;
    }

    private static bool CanMove2048()
    {
        for (var row = 0; row < 4; row++)
        {
            for (var column = 0; column < 4; column++)
            {
                if (Board2048[row, column] == 0)
                    return true;
                if (column < 3 && Board2048[row, column] == Board2048[row, column + 1])
                    return true;
                if (row < 3 && Board2048[row, column] == Board2048[row + 1, column])
                    return true;
            }
        }
        return false;
    }

    private static string Render2048()
    {
        var text = new StringBuilder();
        text.AppendLine($"Score: {_score2048}");
        text.AppendLine("+------+------+------+------+");
        for (var row = 0; row < 4; row++)
        {
            text.Append('|');
            for (var column = 0; column < 4; column++)
                text.Append($" {Board2048[row, column],4} |");
            text.AppendLine();
            text.AppendLine("+------+------+------+------+");
        }
        return text.ToString().TrimEnd();
    }
}
