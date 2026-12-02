using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
#endif

// Handles Game Over display and full Scene Restart / Scene Transition management.
// Automatically hooks into PursuitEvasionManager if present in the scene, and works either
// with its built-in Game Over overlay (zero UI setup needed) or with a custom Unity Canvas panel.
public class GameOverSceneManager : MonoBehaviour
{
    public static GameOverSceneManager Instance { get; private set; }

    [Header("References")]
    [Tooltip("Auto-found if left empty. Subscribes to round end events to trigger Game Over.")]
    public PursuitEvasionManager matchManager;

    [Header("Game Over Behavior")]
    [Tooltip("Disables PursuitEvasionManager.autoRestartRounds so the Game Over screen stays open until restart.")]
    public bool waitForManualRestart = true;
    [Tooltip("Freezes Time.timeScale = 0 while the Game Over screen is shown.")]
    public bool pauseTimeOnGameOver = true;
    [Tooltip("Allow pressing Space / Enter on the Game Over screen to reload the scene.")]
    public bool allowKeyboardRestart = true;

    [Header("Scene Navigation")]
    [Tooltip("Optional Main Menu scene name (leave empty to hide the Main Menu button).")]
    public string mainMenuSceneName = "";

    [Header("UI Settings (Zero-Setup Overlay or Custom Canvas)")]
    [Tooltip("Draws a built-in centered Game Over popup when gameOverPanel is not assigned.")]
    public bool useBuiltInOverlay = true;
    [Tooltip("Optional custom Unity UI Canvas panel toggled on Game Over.")]
    public GameObject gameOverPanel;

    [Header("Events")]
    public UnityEvent onGameOver;
    public UnityEvent onSceneRestarting;

    public bool IsGameOver { get; private set; }
    public string GameOverTitle { get; private set; } = "GAME OVER";
    public string GameOverDetails { get; private set; } = "";

    private Texture2D _backdropTex;
    private Texture2D _cardTex;

    void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
        Time.timeScale = 1f;

        if (gameOverPanel != null)
        {
            gameOverPanel.SetActive(false);
        }
    }

    void OnEnable()
    {
        BindMatchManager();
    }

    void Start()
    {
        BindMatchManager();
    }

    void OnDisable()
    {
        UnbindMatchManager();
    }

    void OnDestroy()
    {
        UnbindMatchManager();
        Time.timeScale = 1f;
        if (Instance == this) Instance = null;

        if (_backdropTex != null) Destroy(_backdropTex);
        if (_cardTex != null) Destroy(_cardTex);
    }

    void Update()
    {
        if (!IsGameOver || !allowKeyboardRestart)
            return;

        if (WasConfirmRestartPressed())
        {
            RestartCurrentScene();
        }
        else if (matchManager != null && WasQuickRoundRestartPressed())
        {
            RestartRoundOnly();
        }
    }

    void BindMatchManager()
    {
        if (matchManager == null)
        {
            matchManager = FindFirstObjectByType<PursuitEvasionManager>();
        }

        if (matchManager != null)
        {
            if (waitForManualRestart)
            {
                matchManager.autoRestartRounds = false;
            }

            matchManager.OnRoundEnded -= HandleMatchRoundEnded;
            matchManager.OnRoundEnded += HandleMatchRoundEnded;
            matchManager.OnRoundStarted -= HandleMatchRoundStarted;
            matchManager.OnRoundStarted += HandleMatchRoundStarted;
        }
    }

    void UnbindMatchManager()
    {
        if (matchManager != null)
        {
            matchManager.OnRoundEnded -= HandleMatchRoundEnded;
            matchManager.OnRoundStarted -= HandleMatchRoundStarted;
        }
    }

    void HandleMatchRoundEnded(PursuitEvasionManager.MatchState outcome, float elapsedSec)
    {
        string title;
        switch (outcome)
        {
            case PursuitEvasionManager.MatchState.PursuerWon:
                title = "GAME OVER — PURSUER WINS";
                break;
            case PursuitEvasionManager.MatchState.EvaderEscaped:
                title = "GAME OVER — EVADER ESCAPED";
                break;
            case PursuitEvasionManager.MatchState.TimeoutEvaderSurvived:
                title = "GAME OVER — TIME UP (EVADER SURVIVED)";
                break;
            default:
                title = "GAME OVER";
                break;
        }

        string details = $"Round {matchManager.roundNumber} finished in {elapsedSec:F2}s\n" +
                         $"Score — Pursuer: {matchManager.pursuerWins}  |  Evader: {matchManager.evaderEscapes + matchManager.evaderTimeouts}";

        TriggerGameOver(title, details);
    }

    void HandleMatchRoundStarted()
    {
        HideGameOver();
    }

    // --- Public API (Callable from code or Unity UI Button OnClick events) ---

    public void TriggerGameOver(string title = "GAME OVER", string details = "")
    {
        IsGameOver = true;
        GameOverTitle = title;
        GameOverDetails = details;

        if (pauseTimeOnGameOver)
        {
            Time.timeScale = 0f;
        }

        if (gameOverPanel != null)
        {
            gameOverPanel.SetActive(true);
        }

        onGameOver?.Invoke();
    }

    public void HideGameOver()
    {
        IsGameOver = false;
        Time.timeScale = 1f;

        if (gameOverPanel != null)
        {
            gameOverPanel.SetActive(false);
        }
    }

    [ContextMenu("Restart Current Scene")]
    public void RestartCurrentScene()
    {
        Time.timeScale = 1f;
        IsGameOver = false;
        onSceneRestarting?.Invoke();

        Scene active = SceneManager.GetActiveScene();
        if (active.buildIndex >= 0)
        {
            SceneManager.LoadScene(active.buildIndex);
        }
        else
        {
#if UNITY_EDITOR
            // Allows reloading scenes in Editor Play Mode even if not yet added to Build Settings
            EditorSceneManager.LoadSceneInPlayMode(active.path, new LoadSceneParameters(LoadSceneMode.Single));
#else
            SceneManager.LoadScene(active.name);
#endif
        }
    }

    public void RestartRoundOnly()
    {
        HideGameOver();
        if (matchManager != null)
        {
            matchManager.BeginRound(regenerateCity: false);
        }
        else
        {
            RestartCurrentScene();
        }
    }

    public void LoadMainMenu()
    {
        if (string.IsNullOrEmpty(mainMenuSceneName))
        {
            Debug.LogWarning("[GameOverSceneManager] mainMenuSceneName is not set.");
            return;
        }
        LoadSceneByName(mainMenuSceneName);
    }

    public void LoadSceneByName(string sceneName)
    {
        if (string.IsNullOrEmpty(sceneName)) return;

        Time.timeScale = 1f;
        IsGameOver = false;
        onSceneRestarting?.Invoke();
        SceneManager.LoadScene(sceneName);
    }

    public void QuitGame()
    {
        Time.timeScale = 1f;
#if UNITY_EDITOR
        EditorApplication.isPlaying = false;
#else
        Application.Quit();
#endif
    }

    // --- Input Helpers ---

    static bool WasConfirmRestartPressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null &&
               (Keyboard.current.enterKey.wasPressedThisFrame ||
                Keyboard.current.numpadEnterKey.wasPressedThisFrame ||
                Keyboard.current.spaceKey.wasPressedThisFrame);
#elif ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.Space);
#else
        return false;
#endif
    }

    static bool WasQuickRoundRestartPressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null && Keyboard.current.rKey.wasPressedThisFrame;
#elif ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetKeyDown(KeyCode.R);
#else
        return false;
#endif
    }

    // --- Built-in Game Over Overlay ---

    void EnsureTextures()
    {
        if (_backdropTex == null)
        {
            _backdropTex = new Texture2D(1, 1);
            _backdropTex.SetPixel(0, 0, new Color(0f, 0f, 0f, 0.65f));
            _backdropTex.Apply();
        }
        if (_cardTex == null)
        {
            _cardTex = new Texture2D(1, 1);
            _cardTex.SetPixel(0, 0, new Color(0.11f, 0.13f, 0.18f, 0.96f));
            _cardTex.Apply();
        }
    }

    void OnGUI()
    {
        if (!IsGameOver || !useBuiltInOverlay || gameOverPanel != null)
            return;

        EnsureTextures();

        // Dim full screen
        GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), _backdropTex);

        bool hasMainMenu = !string.IsNullOrEmpty(mainMenuSceneName);
        float cardW = 430f;
        float cardH = hasMainMenu ? 265f : 225f;
        float x = (Screen.width - cardW) * 0.5f;
        float y = (Screen.height - cardH) * 0.5f;

        GUI.DrawTexture(new Rect(x, y, cardW, cardH), _cardTex);
        GUI.Box(new Rect(x, y, cardW, cardH), "");

        GUIStyle titleStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 18,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter
        };
        titleStyle.normal.textColor = Color.white;

        GUIStyle detailStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 13,
            alignment = TextAnchor.MiddleCenter,
            wordWrap = true
        };
        detailStyle.normal.textColor = new Color(0.85f, 0.88f, 0.94f);

        float curY = y + 20f;
        GUI.Label(new Rect(x + 16f, curY, cardW - 32f, 34f), GameOverTitle, titleStyle);
        curY += 40f;

        if (!string.IsNullOrEmpty(GameOverDetails))
        {
            GUI.Label(new Rect(x + 20f, curY, cardW - 40f, 44f), GameOverDetails, detailStyle);
            curY += 52f;
        }
        else
        {
            curY += 16f;
        }

        float btnW = cardW - 60f;
        float btnX = x + 30f;
        float btnH = 34f;

        if (GUI.Button(new Rect(btnX, curY, btnW, btnH), "Restart Scene  [Space / Enter]"))
        {
            RestartCurrentScene();
        }
        curY += btnH + 10f;

        if (matchManager != null)
        {
            float halfW = (btnW - 10f) * 0.5f;
            if (GUI.Button(new Rect(btnX, curY, halfW, btnH), "Next Round  [R]"))
            {
                RestartRoundOnly();
            }
            if (GUI.Button(new Rect(btnX + halfW + 10f, curY, halfW, btnH), "Quit"))
            {
                QuitGame();
            }
            curY += btnH + 10f;
        }
        else
        {
            if (GUI.Button(new Rect(btnX, curY, btnW, btnH), "Quit"))
            {
                QuitGame();
            }
            curY += btnH + 10f;
        }

        if (hasMainMenu)
        {
            if (GUI.Button(new Rect(btnX, curY, btnW, btnH), "Main Menu"))
            {
                LoadMainMenu();
            }
        }
    }
}
