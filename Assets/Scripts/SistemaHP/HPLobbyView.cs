using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

/// Gerencia a UI do lobby e o countdown de inicio.
public class HPLobbyView : MonoBehaviour
{
    [Header("Lobby")]
    [SerializeField] private GameObject lobbyRoot;
    [SerializeField] private Text lobbyText;
    [SerializeField] private Button addBotButton;

    [Header("Countdown")]
    [SerializeField] private GameObject countdownRoot;
    [SerializeField] private Text countdownText;

    private void Awake()
    {
        if (addBotButton == null)
        {
            GameObject go = GameObject.Find("AddBotButton");
            if (go != null) addBotButton = go.GetComponent<Button>();
        }
        HideAll();
    }

    public void BindAddBot(UnityAction onClick)
    {
        if (addBotButton == null) return;
        addBotButton.onClick.RemoveAllListeners();
        if (onClick != null) addBotButton.onClick.AddListener(onClick);
    }

    public void SetAddBotVisible(bool visible, bool interactable = true)
    {
        if (addBotButton == null) return;
        addBotButton.gameObject.SetActive(visible);
        addBotButton.interactable = visible && interactable;
    }

    public void ShowLobby(int playerCount, int maxPlayers, int countdownSeconds)
    {
        if (lobbyRoot != null) lobbyRoot.SetActive(true);
        if (countdownRoot != null) countdownRoot.SetActive(false);

        if (lobbyText == null) return;

        if (playerCount < 2)
            lobbyText.text = "Aguardando jogadores...\n" + playerCount + "/" + maxPlayers;
        else
            lobbyText.text = "Iniciando em " + countdownSeconds + "s\n" + playerCount + "/" + maxPlayers;
    }

    public void ShowCountdown(int secondsRemaining)
    {
        if (lobbyRoot != null) lobbyRoot.SetActive(false);
        if (countdownRoot != null) countdownRoot.SetActive(true);
        if (addBotButton != null) addBotButton.gameObject.SetActive(false);

        if (countdownText != null)
            countdownText.text = secondsRemaining > 0
                ? secondsRemaining + "..."
                : "Comecar!";
    }

    public void HideAll()
    {
        if (lobbyRoot != null) lobbyRoot.SetActive(false);
        if (countdownRoot != null) countdownRoot.SetActive(false);
        if (addBotButton != null) addBotButton.gameObject.SetActive(false);
    }
}
