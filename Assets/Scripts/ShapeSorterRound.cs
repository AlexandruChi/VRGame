using UnityEngine;

// The shape sorter's game states, with a clock on the paper. Add it next to ShapeSorterGame (the Play Area) and hook
// buttons' On Pressed to the functions below. Each state allows only some of them; the others do nothing:
//
//   Menu     (at the start)  StartGame -> Running,  CycleSize
//   Running  (clock counts)  StartGame -> Running (restart),  MainMenu -> Menu;  every hole green -> End
//   End      (time shown)    StartGame -> Running (play again),  MainMenu -> Menu
//
//   - StartGame(): GenerateHoles + GeneratePieces (that round's shapes), clock from 00:00.00.
//   - MainMenu(): EmptyBox + GeneratePieces (all 20 shapes), box size ("2 X 5") on the paper.
//   - CycleSize(): one column more (2 X 5 goes back to 2 X 2) with SetColumns, shows the size.
//   - StopGame(): stops the clock, the time stays on the paper (called by itself when every hole is green).
// To change what a state allows, edit Allowed() below.
[RequireComponent(typeof(ShapeSorterGame))]
public class ShapeSorterRound : MonoBehaviour
{
    public enum State { Menu, Running, End }
    enum Action { StartGame, MainMenu, CycleSize, StopGame }

    public State Current { get; private set; } = State.Menu;

    ShapeSorterGame game;
    float startTime;

    static bool Allowed(State s, Action a)
    {
        switch (s)
        {
            case State.Menu: return a == Action.StartGame || a == Action.CycleSize;
            case State.Running: return a == Action.StartGame || a == Action.MainMenu || a == Action.StopGame;
            case State.End: return a == Action.StartGame || a == Action.MainMenu;
        }
        return false;
    }

    void Awake()
    {
        game = GetComponent<ShapeSorterGame>();
        game.AllFitted += StopGame;
    }

    void OnDestroy()
    {
        if (game != null) game.AllFitted -= StopGame;
    }

    public void StartGame()
    {
        if (!Allowed(Current, Action.StartGame)) return;
        game.GenerateHoles();
        game.GeneratePieces();
        startTime = Time.time;
        Current = State.Running;
        ShowTime(0f);
    }

    public void StopGame()
    {
        if (!Allowed(Current, Action.StopGame)) return;
        Current = State.End;
        ShowTime(Time.time - startTime);
    }

    public void MainMenu()
    {
        if (!Allowed(Current, Action.MainMenu)) return;
        game.EmptyBox();
        game.GeneratePieces();
        Current = State.Menu;
        ShowSize();
    }

    public void CycleSize()
    {
        if (!Allowed(Current, Action.CycleSize)) return;
        game.SetColumns(game.BoxColumns >= 5 ? 2 : game.BoxColumns + 1);
        ShowSize();
    }

    void Update()
    {
        if (Current == State.Running) ShowTime(Time.time - startTime);
    }

    void ShowSize()
    {
        if (game.Display != null) game.Display.text = "2 X " + game.BoxColumns;
    }

    // mm:ss.hh
    void ShowTime(float t)
    {
        if (game.Display == null) return;
        int hundredths = Mathf.FloorToInt(t * 100f);
        game.Display.text = $"{hundredths / 6000:00}:{hundredths / 100 % 60:00}.{hundredths % 100:00}";
    }
}
