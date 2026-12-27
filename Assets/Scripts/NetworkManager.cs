using System.Collections.Generic;
using Photon.Pun;
using Photon.Realtime;
using ExitGames.Client.Photon;
using UnityEngine;
using UnityEngine.UI;

/// Gerencia conexão Photon com fluxo de entrada:
/// — Jogador define apelido, configura sala opcionalmente e escolhe Host, Entrar ou Buscar Salas.
/// — Ao entrar na sala, exibe barra com Copiar Link, + Bot (Host), Iniciar Agora (Host) e Sair.
/// — Assentos de jogadores ficam em Player.CustomProperties ("s0".."s7").
/// — Assentos de bots ficam em Room.CustomProperties ("b0".."b7").
[RequireComponent(typeof(PhotonView))]
public class HPNetworkManager : MonoBehaviourPunCallbacks
{
    public static HPNetworkManager Instance { get; private set; }

    // ── Configurações ─────────────────────────────────────────────────────────

    [Header("Photon")]
    [SerializeField] private string gameVersion = "1.0";

    [Header("UI — tela de espera (opcional)")]
    [SerializeField] private GameObject waitingPanel;   // exibido enquanto conecta
    [SerializeField] private Text       statusText;     // "Conectando…" / "Aguardando…"
    [SerializeField] private Text       linkText;       // exibe o link compartilhável

    [Header("UI — Entrada (Host/Entrar)")]
    [SerializeField] private GameObject entryPanel;
    [SerializeField] private Button     hostButton;
    [SerializeField] private Button     joinButton;
    [SerializeField] private GameObject joinPanel;
    [SerializeField] private InputField joinRoomInput;
    [SerializeField] private Button     joinConfirmButton;
    [SerializeField] private Text       entryErrorText;

    [Header("UI — Código da sala (opcional)")]
    [SerializeField] private Text       roomCodeDisplay; // exibe apenas o código (ex: "XKBR")

    [Header("Labels de nome sobre cada personagem (opcional)")]
    [SerializeField] private Text[] seatLabels = new Text[8];

    [Header("Referência ao GameManager")]
    [SerializeField] private HPGameManager gameManager;

    // ── Propriedades internas ─────────────────────────────────────────────────

    private const string SEAT_KEY_PREFIX      = "s";
    private const string BOT_KEY_PREFIX       = "b";
    private const string ROOM_STARTED_KEY     = "gs";
    private const string ROOM_MAX_PLAYERS_KEY = "mp";
    private const string ROOM_TURN_TIME_KEY   = "tt";
    private const string URL_PARAM            = "room";   // ?room=XKBR
    private const string PREF_NICKNAME        = "hp_nickname";

    private enum ConnectIntent { None, Host, Join, Browse }

    private ConnectIntent pendingIntent   = ConnectIntent.None;
    private string        pendingRoomCode = null;
    private bool          isConnecting;

    // Configurações escolhidas pelo host antes de criar a sala
    private int   configuredMaxPlayers = 8;
    private float configuredTurnTime   = 30f;
    private bool  configuredPublicRoom = true;

    private static readonly int[] TURN_TIME_OPTIONS = { 15, 20, 30, 45 };
    private int turnTimeOptionIndex = 2; // 30s

    // Lista de salas públicas recebida do lobby Photon
    private readonly List<RoomInfo> cachedRooms = new List<RoomInfo>();

    // ── UI gerada em runtime (sem precisar mexer no Inspector) ────────────────
    private Font       uiFont;
    private GameObject entryExtrasPanel;
    private InputField nicknameInput;
    private Text       maxPlayersValueText;
    private Text       turnTimeValueText;
    private Text       visibilityValueText;
    private Transform  roomListContainer;
    private Text       roomListStatusText;
    private Button     browseRoomsButton;

    private GameObject roomControlsBar;
    private Text       roomBarCodeText;
    private Button     copyLinkButton;
    private Text       copyLinkButtonText;
    private Button     barAddBotButton;
    private Button     barStartButton;
    private Button     leaveRoomButton;
    private float      copyFeedbackTimer;

    // ── Unity lifecycle ───────────────────────────────────────────────────────

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    private void Start()
    {
        if (gameManager == null)
            gameManager = FindObjectOfType<HPGameManager>();
        if (roomCodeDisplay == null)
            roomCodeDisplay = FindTextByName("RoomCodeDisplay");

        uiFont = GetDefaultFont();

        string savedNick = PlayerPrefs.GetString(PREF_NICKNAME, "");
        if (string.IsNullOrWhiteSpace(savedNick))
            savedNick = "Jogador" + Random.Range(10, 99);

        PhotonNetwork.GameVersion            = gameVersion;
        PhotonNetwork.AutomaticallySyncScene = false;
        PhotonNetwork.NickName               = savedNick;

        SetupEntryUI();
        BuildRuntimeUI(savedNick);

        if (waitingPanel != null) waitingPanel.SetActive(false);
        SetStatus("");
        ShowEntry(true);
        SetRoomControlsVisible(false);
    }

    private void Update()
    {
        if (copyFeedbackTimer > 0f)
        {
            copyFeedbackTimer -= Time.deltaTime;
            if (copyFeedbackTimer <= 0f && copyLinkButtonText != null)
                copyLinkButtonText.text = "Copiar Link";
        }
    }

    private void SetupEntryUI()
    {
        string urlCode = ReadRoomCodeFromURL();
        if (joinRoomInput != null && !string.IsNullOrEmpty(urlCode))
            joinRoomInput.text = urlCode;

        if (hostButton != null)
        {
            hostButton.onClick.RemoveAllListeners();
            hostButton.onClick.AddListener(StartHost);
        }
        if (joinButton != null)
        {
            joinButton.onClick.RemoveAllListeners();
            joinButton.onClick.AddListener(ShowJoinPanel);
        }
        if (joinConfirmButton != null)
        {
            joinConfirmButton.onClick.RemoveAllListeners();
            joinConfirmButton.onClick.AddListener(StartJoin);
        }

        if (joinPanel != null) joinPanel.SetActive(false);
        SetEntryError("");
    }

    private void ShowJoinPanel()
    {
        if (joinPanel != null) joinPanel.SetActive(true);
        if (joinRoomInput != null)
        {
            joinRoomInput.Select();
            joinRoomInput.ActivateInputField();
        }
    }

    private void ApplyNicknameFromInput()
    {
        string nick = nicknameInput != null ? nicknameInput.text.Trim() : PhotonNetwork.NickName;
        if (string.IsNullOrWhiteSpace(nick))
            nick = "Jogador" + Random.Range(10, 99);
        if (nick.Length > 16)
            nick = nick.Substring(0, 16);

        PhotonNetwork.NickName = nick;
        PlayerPrefs.SetString(PREF_NICKNAME, nick);
        PlayerPrefs.Save();
        if (nicknameInput != null) nicknameInput.text = nick;
    }

    private void StartHost()
    {
        ApplyNicknameFromInput();
        pendingIntent   = ConnectIntent.Host;
        pendingRoomCode = null;
        StartConnection();
    }

    private void StartJoin()
    {
        string code = joinRoomInput != null ? joinRoomInput.text.Trim() : "";
        if (string.IsNullOrEmpty(code))
        {
            SetEntryError("Digite o código da sala.");
            return;
        }
        JoinByCode(code);
    }

    private void JoinByCode(string code)
    {
        ApplyNicknameFromInput();
        pendingIntent   = ConnectIntent.Join;
        pendingRoomCode = code.ToUpper().Trim();
        StartConnection();
    }

    private void BrowseRooms()
    {
        ApplyNicknameFromInput();
        pendingIntent   = ConnectIntent.Browse;
        pendingRoomCode = null;

        if (roomListStatusText != null)
            roomListStatusText.text = "Buscando salas...";

        if (PhotonNetwork.InLobby)
        {
            RebuildRoomListUI();
            return;
        }

        if (PhotonNetwork.IsConnectedAndReady && !PhotonNetwork.InRoom)
        {
            PhotonNetwork.JoinLobby(TypedLobby.Default);
            return;
        }

        if (isConnecting) return;
        isConnecting = true;
        PhotonNetwork.ConnectUsingSettings();
    }

    private void StartConnection()
    {
        if (isConnecting) return;
        SetEntryError("");
        ShowEntry(false);
        SetStatus(pendingIntent == ConnectIntent.Join ? "Entrando na sessão..." : "Iniciando sessão...");
        if (waitingPanel != null) waitingPanel.SetActive(true);

        if (PhotonNetwork.InLobby)
        {
            ExecutePendingIntent();
            return;
        }

        if (PhotonNetwork.IsConnectedAndReady && !PhotonNetwork.InRoom)
        {
            PhotonNetwork.JoinLobby(TypedLobby.Default);
            return;
        }

        isConnecting = true;
        Debug.Log("[Network] Tentando conectar ao Photon...");
        PhotonNetwork.ConnectUsingSettings();
    }

    private void ExecutePendingIntent()
    {
        if (pendingIntent == ConnectIntent.Join && !string.IsNullOrEmpty(pendingRoomCode))
        {
            Debug.Log($"[Network] Tentando entrar na sala: {pendingRoomCode}");
            JoinRoom(pendingRoomCode);
        }
        else if (pendingIntent == ConnectIntent.Host)
        {
            Debug.Log("[Network] Criando nova sala...");
            CreateRoom();
        }
        else
        {
            // Modo Browse: permanece no lobby exibindo as salas
            isConnecting = false;
            if (waitingPanel != null) waitingPanel.SetActive(false);
            ShowEntry(true);
            RebuildRoomListUI();
        }
    }

    private void ShowEntry(bool show)
    {
        if (entryPanel != null) entryPanel.SetActive(show);
        if (entryExtrasPanel != null) entryExtrasPanel.SetActive(show);
        if (!show && joinPanel != null) joinPanel.SetActive(false);
    }

    private void SetEntryError(string msg)
    {
        if (entryErrorText != null) entryErrorText.text = msg;
    }

    // ── Callbacks Photon — Conexão ────────────────────────────────────────────

    public override void OnConnectedToMaster()
    {
        Debug.Log("[Network] ✓ Conectado ao servidor Photon. Entrando no lobby...");
        PhotonNetwork.JoinLobby(TypedLobby.Default);
    }

    public override void OnJoinedLobby()
    {
        Debug.Log("[Network] ✓ Lobby Photon pronto.");
        isConnecting = false;
        ExecutePendingIntent();
    }

    public override void OnRoomListUpdate(List<RoomInfo> roomList)
    {
        foreach (var info in roomList)
        {
            int idx = cachedRooms.FindIndex(r => r.Name == info.Name);
            if (info.RemovedFromList || !info.IsOpen || !info.IsVisible)
            {
                if (idx >= 0) cachedRooms.RemoveAt(idx);
            }
            else
            {
                if (idx >= 0) cachedRooms[idx] = info;
                else cachedRooms.Add(info);
            }
        }
        RebuildRoomListUI();
    }

    public override void OnDisconnected(DisconnectCause cause)
    {
        Debug.LogWarning($"[Network] ✗ Desconectado: {cause}");
        SetStatus("Desconectado: " + cause);
        isConnecting = false;
        cachedRooms.Clear();
        RebuildRoomListUI();
        SetRoomControlsVisible(false);
        if (waitingPanel != null) waitingPanel.SetActive(false);
        ShowEntry(true);
    }

    // ── Criar / Entrar / Sair ─────────────────────────────────────────────────

    private void CreateRoom()
    {
        string code = GenerateRoomCode();
        var props = new Hashtable
        {
            { ROOM_STARTED_KEY, false },
            { ROOM_MAX_PLAYERS_KEY, configuredMaxPlayers },
            { ROOM_TURN_TIME_KEY, configuredTurnTime }
        };
        var options = new RoomOptions
        {
            MaxPlayers                   = (byte)Mathf.Clamp(configuredMaxPlayers, 2, 8),
            IsVisible                    = configuredPublicRoom,
            IsOpen                       = true,
            CustomRoomProperties         = props,
            CustomRoomPropertiesForLobby = new[] { ROOM_STARTED_KEY, ROOM_MAX_PLAYERS_KEY, ROOM_TURN_TIME_KEY }
        };
        PhotonNetwork.JoinOrCreateRoom(code, options, TypedLobby.Default);
    }

    private void JoinRoom(string code)
    {
        PhotonNetwork.JoinRoom(code.ToUpper().Trim());
    }

    public void LeaveRoom()
    {
        if (PhotonNetwork.InRoom)
        {
            pendingIntent = ConnectIntent.Browse;
            PhotonNetwork.LeaveRoom();
        }
        else
        {
            SetRoomControlsVisible(false);
            ShowEntry(true);
        }
    }

    public override void OnLeftRoom()
    {
        SetRoomControlsVisible(false);
        ShowEntry(true);
        gameManager?.OnNetworkLeftRoom();
        if (PhotonNetwork.IsConnectedAndReady && !PhotonNetwork.InLobby)
            PhotonNetwork.JoinLobby(TypedLobby.Default);
    }

    public override void OnJoinedRoom()
    {
        pendingIntent = ConnectIntent.None;
        ClearLocalSeat();

        string code = PhotonNetwork.CurrentRoom.Name;
        string link = BuildShareLink(code);
        if (linkText != null) linkText.text = link;
        if (roomCodeDisplay != null)
            roomCodeDisplay.text = code;
        if (roomBarCodeText != null)
            roomBarCodeText.text = "Sala: " + code;

        SetStatus("Na sessão — escolha um personagem.");
        isConnecting = false;
        if (waitingPanel != null) waitingPanel.SetActive(false);
        ShowEntry(false);
        SetRoomControlsVisible(true);
        RefreshRoomControls();
        RefreshSeats();
        gameManager?.OnNetworkJoinedRoom();
    }

    public override void OnJoinRoomFailed(short returnCode, string message)
    {
        Debug.LogWarning($"[Network] Falha ao entrar na sala ({returnCode}): {message}");
        SetStatus("Falha ao entrar na sala.");
        SetEntryError("Sessão não encontrada ou indisponível.");
        isConnecting = false;
        pendingIntent = ConnectIntent.None;
        if (waitingPanel != null) waitingPanel.SetActive(false);
        ShowEntry(true);
    }

    public override void OnCreateRoomFailed(short returnCode, string message)
    {
        Debug.LogWarning($"[Network] Falha ao criar sala ({returnCode}): {message}");
        SetStatus("Erro ao criar sessão.");
        SetEntryError("Não foi possível criar a sessão.");
        isConnecting = false;
        pendingIntent = ConnectIntent.None;
        if (waitingPanel != null) waitingPanel.SetActive(false);
        ShowEntry(true);
    }

    // ── Callbacks de sala ─────────────────────────────────────────────────────

    public override void OnPlayerEnteredRoom(Player newPlayer)
    {
        RefreshSeats();
        if (PhotonNetwork.IsMasterClient)
            gameManager?.OnNetworkPlayerCountChanged(PhotonNetwork.CurrentRoom.PlayerCount);
    }

    public override void OnPlayerLeftRoom(Player otherPlayer)
    {
        RefreshSeats();
        if (PhotonNetwork.IsMasterClient)
            gameManager?.OnNetworkPlayerCountChanged(PhotonNetwork.CurrentRoom.PlayerCount);
    }

    public override void OnMasterClientSwitched(Player newMasterClient)
    {
        RefreshRoomControls();
        if (PhotonNetwork.IsMasterClient)
            gameManager?.OnBecameMaster();
    }

    public override void OnRoomPropertiesUpdate(Hashtable props)
    {
        RefreshSeats();
        RefreshRoomControls();
    }

    public override void OnPlayerPropertiesUpdate(Player p, Hashtable props)
    {
        RefreshSeats();
        RefreshRoomControls();
    }

    // ── Assentos (jogadores + bots) ───────────────────────────────────────────

    public void RequestSeat(int seatIndex)
    {
        if (PhotonNetwork.CurrentRoom == null) return;
        if (IsGameStarted()) return;
        photonView.RPC(nameof(RPC_RequestSeat), RpcTarget.MasterClient, seatIndex);
    }

    [PunRPC]
    private void RPC_RequestSeat(int seatIndex, PhotonMessageInfo info)
    {
        if (!PhotonNetwork.IsMasterClient) return;
        if (IsGameStarted()) return;
        if (seatIndex < 0 || seatIndex >= GetRoomMaxPlayers()) return;
        if (GetSeatOwner(seatIndex) != 0) return;

        photonView.RPC(nameof(RPC_ConfirmSeat), info.Sender, seatIndex);
    }

    [PunRPC]
    private void RPC_ConfirmSeat(int seatIndex)
    {
        if (PhotonNetwork.CurrentRoom == null) return;
        if (IsGameStarted()) return;
        if (seatIndex < 0 || seatIndex >= GetRoomMaxPlayers()) return;
        SetLocalSeat(seatIndex);
        RefreshSeats();
    }

    public bool TryAddBotSeat()
    {
        if (!PhotonNetwork.IsMasterClient || PhotonNetwork.CurrentRoom == null) return false;
        if (IsGameStarted()) return false;

        int max = GetRoomMaxPlayers();
        for (int i = 0; i < max; i++)
        {
            if (GetSeatOwner(i) == 0)
            {
                PhotonNetwork.CurrentRoom.SetCustomProperties(
                    new Hashtable { { BOT_KEY_PREFIX + i, true } });
                RefreshSeats();
                RefreshRoomControls();
                return true;
            }
        }
        return false;
    }

    public bool IsBotSeat(int idx)
    {
        if (PhotonNetwork.CurrentRoom == null) return false;
        string key = BOT_KEY_PREFIX + idx;
        return PhotonNetwork.CurrentRoom.CustomProperties.TryGetValue(key, out object v)
               && v is bool b && b;
    }

    public void ClearBotSeats()
    {
        if (!PhotonNetwork.IsMasterClient || PhotonNetwork.CurrentRoom == null) return;
        var clear = new Hashtable();
        for (int i = 0; i < 8; i++) clear[BOT_KEY_PREFIX + i] = false;
        PhotonNetwork.CurrentRoom.SetCustomProperties(clear);
    }

    private void ClearLocalSeat()
    {
        if (PhotonNetwork.LocalPlayer == null) return;
        var release = new Hashtable();
        for (int i = 0; i < 8; i++) release[SEAT_KEY_PREFIX + i] = false;
        PhotonNetwork.LocalPlayer.SetCustomProperties(release);
    }

    private void SetLocalSeat(int seatIndex)
    {
        var claim = new Hashtable();
        for (int i = 0; i < 8; i++) claim[SEAT_KEY_PREFIX + i] = false;
        claim[SEAT_KEY_PREFIX + seatIndex] = true;
        PhotonNetwork.LocalPlayer.SetCustomProperties(claim);
    }

    /// Retorna ActorNumber (> 0) para jogador real, -(idx+1) para bot, ou 0 se vazio.
    public int GetSeatOwner(int idx)
    {
        string key = SEAT_KEY_PREFIX + idx;
        foreach (var p in PhotonNetwork.PlayerList)
            if (p.CustomProperties.TryGetValue(key, out object v) && v is bool b && b)
                return p.ActorNumber;

        if (IsBotSeat(idx))
            return -(idx + 1);

        return 0;
    }

    public int GetLocalSeatIndex()
    {
        for (int i = 0; i < 8; i++)
        {
            string key = SEAT_KEY_PREFIX + i;
            if (PhotonNetwork.LocalPlayer.CustomProperties.TryGetValue(key, out object v)
                && v is bool b && b)
                return i;
        }
        return -1;
    }

    public Player GetPlayerAtSeat(int idx)
    {
        int actor = GetSeatOwner(idx);
        if (actor <= 0) return null;
        foreach (var p in PhotonNetwork.PlayerList)
            if (p.ActorNumber == actor) return p;
        return null;
    }

    public int OccupiedSeatCount()
    {
        int max = GetRoomMaxPlayers();
        int c = 0;
        for (int i = 0; i < max; i++)
            if (GetSeatOwner(i) != 0) c++;
        return c;
    }

    public int GetRoomMaxPlayers()
    {
        if (PhotonNetwork.CurrentRoom == null) return 8;
        if (PhotonNetwork.CurrentRoom.CustomProperties.TryGetValue(ROOM_MAX_PLAYERS_KEY, out object v) && v is int mp)
            return Mathf.Clamp(mp, 2, 8);
        return Mathf.Clamp(PhotonNetwork.CurrentRoom.MaxPlayers, 2, 8);
    }

    public float GetConfiguredTurnTime(float fallback)
    {
        if (PhotonNetwork.CurrentRoom == null) return fallback;
        if (PhotonNetwork.CurrentRoom.CustomProperties.TryGetValue(ROOM_TURN_TIME_KEY, out object v))
        {
            if (v is float f) return Mathf.Clamp(f, 5f, 120f);
            if (v is int i)   return Mathf.Clamp(i, 5f, 120f);
        }
        return fallback;
    }

    public void MarkGameStarted()
    {
        if (!PhotonNetwork.IsMasterClient) return;
        PhotonNetwork.CurrentRoom.SetCustomProperties(
            new Hashtable { { ROOM_STARTED_KEY, true } });
        PhotonNetwork.CurrentRoom.IsOpen = false;
        SetRoomControlsVisible(false);
    }

    public void MarkGameReturnedToLobby()
    {
        if (PhotonNetwork.IsMasterClient && PhotonNetwork.CurrentRoom != null)
        {
            PhotonNetwork.CurrentRoom.SetCustomProperties(
                new Hashtable { { ROOM_STARTED_KEY, false } });
            PhotonNetwork.CurrentRoom.IsOpen = true;
        }
        SetRoomControlsVisible(true);
        RefreshRoomControls();
    }

    public bool IsGameStarted()
    {
        if (PhotonNetwork.CurrentRoom == null) return false;
        return PhotonNetwork.CurrentRoom.CustomProperties
            .TryGetValue(ROOM_STARTED_KEY, out object v) && v is bool b && b;
    }

    public void SetRoomControlsVisible(bool visible)
    {
        if (roomControlsBar != null)
            roomControlsBar.SetActive(visible && PhotonNetwork.InRoom);
        if (visible)
            RefreshRoomControls();
    }

    private void RefreshRoomControls()
    {
        if (roomControlsBar == null || !PhotonNetwork.InRoom) return;

        bool isHost = PhotonNetwork.IsMasterClient;
        int  seated = OccupiedSeatCount();
        int  max    = GetRoomMaxPlayers();

        if (roomBarCodeText != null)
            roomBarCodeText.text = $"Sala: {PhotonNetwork.CurrentRoom.Name} ({seated}/{max})";

        if (barAddBotButton != null)
        {
            barAddBotButton.gameObject.SetActive(isHost);
            barAddBotButton.interactable = seated < max;
        }
        if (barStartButton != null)
        {
            barStartButton.gameObject.SetActive(isHost);
            barStartButton.interactable = seated >= 2;
        }
    }

    // ── Refresh UI ────────────────────────────────────────────────────────────

    private void RefreshSeats()
    {
        for (int i = 0; i < seatLabels.Length; i++)
        {
            if (seatLabels[i] == null) continue;
            Player p = GetPlayerAtSeat(i);
            if (p != null)
                seatLabels[i].text = p.NickName;
            else if (IsBotSeat(i))
                seatLabels[i].text = "Bot " + (i + 1);
            else
                seatLabels[i].text = "";
        }
        gameManager?.RefreshCharacterVisuals();
        RefreshRoomControls();
    }

    // ── Runtime UI Builder (zero wiring necessário no Inspector) ──────────────

    private void BuildRuntimeUI(string initialNickname)
    {
        Canvas canvas = GetComponentInParent<Canvas>();
        if (canvas == null) canvas = FindObjectOfType<Canvas>();
        if (canvas == null)
        {
            var cgo = new GameObject("HPNetworkUICanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvas = cgo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 50;
            var scaler = cgo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280, 720);
        }

        BuildEntryExtrasPanel(canvas.transform, initialNickname);
        BuildRoomControlsBar(canvas.transform);
    }

    private void BuildEntryExtrasPanel(Transform parent, string initialNickname)
    {
        entryExtrasPanel = CreatePanel("HPEntryExtrasPanel", parent, new Color(0.08f, 0.09f, 0.13f, 0.90f));
        var rt = entryExtrasPanel.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(1f, 0.5f);
        rt.anchorMax = new Vector2(1f, 0.5f);
        rt.pivot     = new Vector2(1f, 0.5f);
        rt.sizeDelta = new Vector2(285f, 365f);
        rt.anchoredPosition = new Vector2(-18f, 0f);

        var vlg = entryExtrasPanel.AddComponent<VerticalLayoutGroup>();
        vlg.padding = new RectOffset(12, 12, 12, 12);
        vlg.spacing = 6f;
        vlg.childControlWidth = true;
        vlg.childControlHeight = false;
        vlg.childForceExpandWidth = true;
        vlg.childForceExpandHeight = false;

        CreateLabel("Title", entryExtrasPanel.transform, "CONFIGURAR SESSÃO", 14, FontStyle.Bold, TextAnchor.MiddleCenter, new Color(0.95f, 0.85f, 0.35f), 22f);

        // Nickname
        CreateLabel("NickLabel", entryExtrasPanel.transform, "Seu apelido:", 12, FontStyle.Normal, TextAnchor.MiddleLeft, Color.white, 18f);
        nicknameInput = CreateInputField("NicknameInput", entryExtrasPanel.transform, initialNickname, 30f);
        nicknameInput.onEndEdit.AddListener(_ => ApplyNicknameFromInput());

        // Max players
        var maxRow = CreateRow("MaxPlayersRow", entryExtrasPanel.transform, 28f);
        CreateLabel("MaxLbl", maxRow.transform, "Máx. jogadores:", 12, FontStyle.Normal, TextAnchor.MiddleLeft, Color.white, 28f, true);
        CreateSmallButton("MaxMinus", maxRow.transform, "-", () => ChangeMaxPlayers(-1), 28f);
        maxPlayersValueText = CreateLabel("MaxVal", maxRow.transform, configuredMaxPlayers.ToString(), 13, FontStyle.Bold, TextAnchor.MiddleCenter, Color.white, 28f);
        SetLayoutWidth(maxPlayersValueText.gameObject, 28f);
        CreateSmallButton("MaxPlus", maxRow.transform, "+", () => ChangeMaxPlayers(1), 28f);

        // Turn time
        var timeRow = CreateRow("TurnTimeRow", entryExtrasPanel.transform, 28f);
        CreateLabel("TimeLbl", timeRow.transform, "Tempo do turno:", 12, FontStyle.Normal, TextAnchor.MiddleLeft, Color.white, 28f, true);
        turnTimeValueText = CreateSmallButtonWithText("TimeBtn", timeRow.transform, $"{(int)configuredTurnTime}s", CycleTurnTime, 64f);

        // Visibility
        var visRow = CreateRow("VisRow", entryExtrasPanel.transform, 28f);
        CreateLabel("VisLbl", visRow.transform, "Sala pública:", 12, FontStyle.Normal, TextAnchor.MiddleLeft, Color.white, 28f, true);
        visibilityValueText = CreateSmallButtonWithText("VisBtn", visRow.transform, "Sim", ToggleVisibility, 64f);

        // Room browser header
        var browseRow = CreateRow("BrowseRow", entryExtrasPanel.transform, 30f);
        CreateLabel("RoomsLbl", browseRow.transform, "Salas abertas:", 12, FontStyle.Bold, TextAnchor.MiddleLeft, new Color(0.6f, 0.9f, 1f), 28f, true);
        browseRoomsButton = CreateButton("BrowseBtn", browseRow.transform, "Buscar", BrowseRooms, new Color(0.18f, 0.45f, 0.78f, 1f), 28f, 76f);

        roomListStatusText = CreateLabel("RoomListStatus", entryExtrasPanel.transform, "Clique em Buscar para listar salas.", 11, FontStyle.Italic, TextAnchor.MiddleCenter, new Color(0.75f, 0.78f, 0.85f), 18f);

        var listBox = CreatePanel("RoomListContainer", entryExtrasPanel.transform, new Color(0.05f, 0.05f, 0.08f, 0.85f));
        var listLe = listBox.AddComponent<LayoutElement>();
        listLe.preferredHeight = 110f;
        var listVlg = listBox.AddComponent<VerticalLayoutGroup>();
        listVlg.padding = new RectOffset(4, 4, 4, 4);
        listVlg.spacing = 4f;
        listVlg.childControlWidth = true;
        listVlg.childControlHeight = false;
        listVlg.childForceExpandWidth = true;
        listVlg.childForceExpandHeight = false;
        roomListContainer = listBox.transform;
    }

    private void BuildRoomControlsBar(Transform parent)
    {
        roomControlsBar = CreatePanel("HPRoomControlsBar", parent, new Color(0.08f, 0.09f, 0.13f, 0.90f));
        var rt = roomControlsBar.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(1f, 1f);
        rt.anchorMax = new Vector2(1f, 1f);
        rt.pivot     = new Vector2(1f, 1f);
        rt.sizeDelta = new Vector2(465f, 44f);
        rt.anchoredPosition = new Vector2(-14f, -12f);

        var hlg = roomControlsBar.AddComponent<HorizontalLayoutGroup>();
        hlg.padding = new RectOffset(8, 8, 6, 6);
        hlg.spacing = 6f;
        hlg.childAlignment = TextAnchor.MiddleRight;
        hlg.childControlWidth = false;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = false;
        hlg.childForceExpandHeight = true;

        roomBarCodeText = CreateLabel("BarCode", roomControlsBar.transform, "Sala: ----", 12, FontStyle.Bold, TextAnchor.MiddleLeft, new Color(0.95f, 0.85f, 0.35f), 32f);
        SetLayoutWidth(roomBarCodeText.gameObject, 118f);

        copyLinkButton = CreateButton("CopyLinkBtn", roomControlsBar.transform, "Copiar Link", CopyRoomLink, new Color(0.22f, 0.45f, 0.72f, 1f), 30f, 88f);
        copyLinkButtonText = copyLinkButton.GetComponentInChildren<Text>();

        barAddBotButton = CreateButton("BarAddBotBtn", roomControlsBar.transform, "+ Bot", () => gameManager?.AddBot(), new Color(0.24f, 0.56f, 0.34f, 1f), 30f, 58f);
        barStartButton  = CreateButton("BarStartBtn", roomControlsBar.transform, "Iniciar", () => gameManager?.ForceStartFromLobby(), new Color(0.80f, 0.52f, 0.14f, 1f), 30f, 66f);
        leaveRoomButton = CreateButton("LeaveRoomBtn", roomControlsBar.transform, "Sair", LeaveRoom, new Color(0.66f, 0.22f, 0.22f, 1f), 30f, 52f);

        roomControlsBar.SetActive(false);
    }

    private void RebuildRoomListUI()
    {
        if (roomListContainer == null) return;
        for (int i = roomListContainer.childCount - 1; i >= 0; i--)
            Destroy(roomListContainer.GetChild(i).gameObject);

        if (cachedRooms.Count == 0)
        {
            if (roomListStatusText != null)
                roomListStatusText.text = PhotonNetwork.InLobby ? "Nenhuma sala aberta no momento." : "Clique em Buscar para listar salas.";
            return;
        }

        if (roomListStatusText != null)
            roomListStatusText.text = $"{cachedRooms.Count} sala(s) aberta(s):";

        int shown = 0;
        foreach (var room in cachedRooms)
        {
            if (shown >= 3) break;
            shown++;
            string rName = room.Name;
            var row = CreateRow("Room_" + rName, roomListContainer, 30f);
            CreateLabel("Info", row.transform, $"{rName}  ({room.PlayerCount}/{room.MaxPlayers})", 12, FontStyle.Normal, TextAnchor.MiddleLeft, Color.white, 28f, true);
            CreateButton("Join", row.transform, "Entrar", () => JoinByCode(rName), new Color(0.18f, 0.62f, 0.36f, 1f), 26f, 62f);
        }
    }

    private void ChangeMaxPlayers(int delta)
    {
        configuredMaxPlayers = Mathf.Clamp(configuredMaxPlayers + delta, 2, 8);
        if (maxPlayersValueText != null)
            maxPlayersValueText.text = configuredMaxPlayers.ToString();
    }

    private void CycleTurnTime()
    {
        turnTimeOptionIndex = (turnTimeOptionIndex + 1) % TURN_TIME_OPTIONS.Length;
        configuredTurnTime = TURN_TIME_OPTIONS[turnTimeOptionIndex];
        if (turnTimeValueText != null)
            turnTimeValueText.text = $"{(int)configuredTurnTime}s";
    }

    private void ToggleVisibility()
    {
        configuredPublicRoom = !configuredPublicRoom;
        if (visibilityValueText != null)
            visibilityValueText.text = configuredPublicRoom ? "Sim" : "Não";
    }

    private void CopyRoomLink()
    {
        if (PhotonNetwork.CurrentRoom == null) return;
        string link = BuildShareLink(PhotonNetwork.CurrentRoom.Name);
        GUIUtility.systemCopyBuffer = link;
        if (copyLinkButtonText != null) copyLinkButtonText.text = "Copiado!";
        copyFeedbackTimer = 2f;
    }

    // ── Pequenos helpers de UI ────────────────────────────────────────────────

    private Font GetDefaultFont()
    {
        Font f = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (f == null) f = Resources.GetBuiltinResource<Font>("Arial.ttf");
        return f;
    }

    private GameObject CreatePanel(string name, Transform parent, Color bg)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        go.GetComponent<Image>().color = bg;
        return go;
    }

    private GameObject CreateRow(string name, Transform parent, float height)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
        go.transform.SetParent(parent, false);
        var le = go.GetComponent<LayoutElement>();
        le.preferredHeight = height;
        var hlg = go.GetComponent<HorizontalLayoutGroup>();
        hlg.spacing = 6f;
        hlg.childAlignment = TextAnchor.MiddleLeft;
        hlg.childControlWidth = false;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = false;
        hlg.childForceExpandHeight = true;
        return go;
    }

    private Text CreateLabel(string name, Transform parent, string text, int size, FontStyle style, TextAnchor align, Color color, float height, bool flex = false)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Text), typeof(LayoutElement));
        go.transform.SetParent(parent, false);
        var t = go.GetComponent<Text>();
        t.font = uiFont;
        t.text = text;
        t.fontSize = size;
        t.fontStyle = style;
        t.alignment = align;
        t.color = color;
        t.raycastTarget = false;
        var le = go.GetComponent<LayoutElement>();
        le.preferredHeight = height;
        if (flex) le.flexibleWidth = 1f;
        return t;
    }

    private InputField CreateInputField(string name, Transform parent, string initialText, float height)
    {
        var go = CreatePanel(name, parent, new Color(0.16f, 0.17f, 0.22f, 1f));
        var le = go.AddComponent<LayoutElement>();
        le.preferredHeight = height;

        var textGo = new GameObject("Text", typeof(RectTransform), typeof(Text));
        textGo.transform.SetParent(go.transform, false);
        var trt = textGo.GetComponent<RectTransform>();
        trt.anchorMin = Vector2.zero;
        trt.anchorMax = Vector2.one;
        trt.offsetMin = new Vector2(8f, 2f);
        trt.offsetMax = new Vector2(-8f, -2f);
        var txt = textGo.GetComponent<Text>();
        txt.font = uiFont;
        txt.fontSize = 13;
        txt.color = Color.white;
        txt.alignment = TextAnchor.MiddleLeft;
        txt.supportRichText = false;

        var input = go.AddComponent<InputField>();
        input.textComponent = txt;
        input.characterLimit = 16;
        input.text = initialText;
        return input;
    }

    private Button CreateButton(string name, Transform parent, string label, UnityEngine.Events.UnityAction onClick, Color color, float height, float width)
    {
        var go = CreatePanel(name, parent, color);
        var le = go.AddComponent<LayoutElement>();
        le.preferredHeight = height;
        le.preferredWidth = width;

        var btn = go.AddComponent<Button>();
        btn.onClick.AddListener(onClick);

        var t = CreateLabel("Label", go.transform, label, 12, FontStyle.Bold, TextAnchor.MiddleCenter, Color.white, height);
        var trt = t.GetComponent<RectTransform>();
        trt.anchorMin = Vector2.zero;
        trt.anchorMax = Vector2.one;
        trt.offsetMin = Vector2.zero;
        trt.offsetMax = Vector2.zero;
        return btn;
    }

    private void CreateSmallButton(string name, Transform parent, string label, UnityEngine.Events.UnityAction onClick, float width)
    {
        CreateButton(name, parent, label, onClick, new Color(0.24f, 0.26f, 0.34f, 1f), 26f, width);
    }

    private Text CreateSmallButtonWithText(string name, Transform parent, string label, UnityEngine.Events.UnityAction onClick, float width)
    {
        var btn = CreateButton(name, parent, label, onClick, new Color(0.24f, 0.26f, 0.34f, 1f), 26f, width);
        return btn.GetComponentInChildren<Text>();
    }

    private static void SetLayoutWidth(GameObject go, float width)
    {
        var le = go.GetComponent<LayoutElement>();
        if (le == null) le = go.AddComponent<LayoutElement>();
        le.preferredWidth = width;
    }

    // ── URL / Link ────────────────────────────────────────────────────────────

    private static string ReadRoomCodeFromURL()
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        try
        {
            string url = Application.absoluteURL;
            int idx = url.IndexOf("?" + URL_PARAM + "=");
            if (idx < 0) idx = url.IndexOf("&" + URL_PARAM + "=");
            if (idx < 0) return null;
            int start = url.IndexOf('=', idx) + 1;
            int end   = url.IndexOf('&', start);
            return end < 0 ? url.Substring(start) : url.Substring(start, end - start);
        }
        catch { return null; }
#else
        string debugRoom = PlayerPrefs.GetString("debug_room", "");
        if (!string.IsNullOrEmpty(debugRoom)) return debugRoom;

        string[] args = System.Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == "-room") return args[i + 1];

        return null;
#endif
    }

    private static string BuildShareLink(string code)
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        string url = Application.absoluteURL;
        int q = url.IndexOf('?');
        string base_url = q >= 0 ? url.Substring(0, q) : url;
        return base_url + "?" + URL_PARAM + "=" + code;
#else
        return "Código da sessão: " + code;
#endif
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string GenerateRoomCode()
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var code = new System.Text.StringBuilder(4);
        for (int i = 0; i < 4; i++)
            code.Append(chars[Random.Range(0, chars.Length)]);
        return code.ToString();
    }

    private void SetStatus(string msg)
    {
        if (statusText != null) statusText.text = msg;
        Debug.Log("[Network] " + msg);
    }

    private static Text FindTextByName(string objectName)
    {
        GameObject go = GameObject.Find(objectName);
        return go != null ? go.GetComponent<Text>() : null;
    }
}
