using UnityEngine;

/// <summary>
/// Controla uma cápsula como personagem NPC com 3 modos de comportamento:
///  1. Buscando  - comportamento original: patrulha, persegue o jogador e puxa conversa.
///  2. Recusado  - o jogador recusou a missão: o NPC vai até (0, 0) do mapa e se recusa a conversar.
///  3. Guiando   - o jogador aceitou a missão: o NPC vai até um Transform configurável, guiando o jogador.
/// Chame OnMissionRefused() / OnMissionAccepted() a partir do sistema de diálogo.
/// Requer um componente CharacterController no mesmo GameObject.
/// </summary>
[RequireComponent(typeof(CharacterController))]
public sealed class NpcCapsuleController : MonoBehaviour
{
    public enum MissionMode
    {
        SeekingPlayer,   // estado original
        Refused,         // vai até (0,0) e não conversa
        Guiding          // guia o jogador até o destino
    }

    private enum State
    {
        Patrolling,
        Chasing,
        Talking,
        Idle,
        MovingToOrigin,
        Guiding,
        WaitingForPlayer
    }

    [Header("Referências")]
    [SerializeField] private Transform player;
    [SerializeField] private Transform[] patrolPoints;
    [SerializeField] private NpcDialogue dialogue;

    [Header("Modo da missão")]
    [SerializeField] private MissionMode missionMode = MissionMode.SeekingPlayer;

    [Header("Movimento")]
    [SerializeField] private float moveSpeed = 3f;
    [SerializeField] private float rotationSpeed = 8f;
    [SerializeField] private float gravity = -9.81f;

    [Header("Patrulha")]
    [SerializeField] private float waypointTolerance = 0.2f;
    [SerializeField] private float waitTimeAtPoint = 1.5f;

    [Header("Detecção do jogador")]
    [SerializeField] private float chaseRadius = 6f;
    [SerializeField] private float stopChaseRadius = 9f;

    [Header("Conversa")]
    [SerializeField] private float talkRadius = 1.8f;
    [SerializeField] private float conversationCooldown = 15f;

    [Header("Recusa (vai até a origem)")]
    [SerializeField] private Vector2 refusePointXZ = Vector2.zero;
    [SerializeField] private float refuseTolerance = 0.3f;

    [Header("Guia (missão aceita)")]
    [Tooltip("Destino para onde o NPC guia o jogador. Pode ser trocado pelo Inspector ou via SetGuideTarget().")]
    [SerializeField] private Transform guideTarget;
    [SerializeField] private float guideTolerance = 0.5f;
    [Tooltip("Se o jogador ficar mais longe que isso, o NPC para e espera.")]
    [SerializeField] private float maxDistanceFromPlayer = 5f;
    [Tooltip("Quando o jogador chegar a essa distância, o NPC volta a andar.")]
    [SerializeField] private float resumeDistance = 3f;

    private CharacterController controller;
    private Vector3 velocity;
    private int currentPatrolIndex;
    private float waitTimer;
    private float conversationCooldownTimer;
    private bool hasGreetedThisEncounter;
    private State currentState = State.Patrolling;

    public MissionMode CurrentMode => missionMode;
    public bool HasReachedGuideTarget { get; private set; }

    // ---------- API pública ----------

    /// <summary>Chamar quando o jogador recusar a missão.</summary>
    public void OnMissionRefused()
    {
        missionMode = MissionMode.Refused;
        currentState = State.MovingToOrigin;
        if (dialogue != null) dialogue.enabled = false; // impede conversa
    }

    /// <summary>Chamar quando o jogador aceitar a missão.</summary>
    public void OnMissionAccepted()
    {
        missionMode = MissionMode.Guiding;
        currentState = State.Guiding;
        HasReachedGuideTarget = false;
    }

    /// <summary>Troca o destino do guia em tempo de execução.</summary>
    public void SetGuideTarget(Transform newTarget)
    {
        guideTarget = newTarget;
        HasReachedGuideTarget = false;
    }

    /// <summary>Volta ao comportamento original.</summary>
    public void ResetToSeeking()
    {
        missionMode = MissionMode.SeekingPlayer;
        currentState = State.Patrolling;
        if (dialogue != null) dialogue.enabled = true;
    }

    // ---------- Unity ----------

    private void Awake()
    {
        controller = GetComponent<CharacterController>();

        if (player == null)
        {
            var playerObj = GameObject.FindGameObjectWithTag("Player");
            if (playerObj != null)
                player = playerObj.transform;
        }

        if (dialogue == null)
            dialogue = GetComponent<NpcDialogue>();
    }

    private void Update()
    {
        ApplyGravity();

        if (conversationCooldownTimer > 0f)
            conversationCooldownTimer -= Time.deltaTime;

        switch (missionMode)
        {
            case MissionMode.SeekingPlayer: UpdateSeeking(); break;
            case MissionMode.Refused:       UpdateRefused(); break;
            case MissionMode.Guiding:       UpdateGuiding(); break;
        }
    }

    // ---------- Modo 1: buscando o jogador (original) ----------

    private void UpdateSeeking()
    {
        UpdateSeekingState();

        switch (currentState)
        {
            case State.Patrolling: Patrol(); break;
            case State.Chasing:    Chase();  break;
        }
    }

    private void UpdateSeekingState()
    {
        bool hasPatrol = patrolPoints != null && patrolPoints.Length > 0;

        if (player == null)
        {
            currentState = hasPatrol ? State.Patrolling : State.Idle;
            return;
        }

        float distanceToPlayer = Vector3.Distance(transform.position, player.position);

        if (distanceToPlayer <= talkRadius)
        {
            if (currentState != State.Talking)
            {
                FaceTarget(player.position);

                if (!hasGreetedThisEncounter && conversationCooldownTimer <= 0f && dialogue != null)
                {
                    dialogue.StartConversation();
                    hasGreetedThisEncounter = true;
                    conversationCooldownTimer = conversationCooldown;
                }
            }

            currentState = State.Talking;
            return;
        }

        if (distanceToPlayer > talkRadius + 0.5f)
            hasGreetedThisEncounter = false;

        if (currentState == State.Chasing && distanceToPlayer > stopChaseRadius)
            currentState = hasPatrol ? State.Patrolling : State.Idle;
        else if (currentState != State.Chasing && distanceToPlayer <= chaseRadius)
            currentState = State.Chasing;
        else if (currentState == State.Talking)
            currentState = State.Chasing;
    }

    private void Patrol()
    {
        if (patrolPoints == null || patrolPoints.Length == 0)
            return;

        Transform target = patrolPoints[currentPatrolIndex];
        if (HorizontalDistance(target.position) <= waypointTolerance)
        {
            waitTimer += Time.deltaTime;
            if (waitTimer >= waitTimeAtPoint)
            {
                waitTimer = 0f;
                currentPatrolIndex = (currentPatrolIndex + 1) % patrolPoints.Length;
            }
            return;
        }

        MoveTowards(target.position);
    }

    private void Chase()
    {
        if (player != null)
            MoveTowards(player.position);
    }

    // ---------- Modo 2: recusou a missão ----------

    private void UpdateRefused()
    {
        // Nunca inicia conversa neste modo.
        Vector3 origin = new Vector3(refusePointXZ.x, transform.position.y, refusePointXZ.y);

        if (HorizontalDistance(origin) > refuseTolerance)
        {
            currentState = State.MovingToOrigin;
            MoveTowards(origin);
        }
        else
        {
            currentState = State.Idle;
        }
    }

    // ---------- Modo 3: aceitou a missão (guia) ----------

    private void UpdateGuiding()
    {
        if (guideTarget == null || HasReachedGuideTarget)
        {
            currentState = State.Idle;
            if (player != null) FaceTarget(player.position);
            return;
        }

        if (HorizontalDistance(guideTarget.position) <= guideTolerance)
        {
            HasReachedGuideTarget = true;
            currentState = State.Idle;
            return;
        }

        if (player != null)
        {
            float distanceToPlayer = HorizontalDistance(player.position);

            if (currentState == State.Guiding && distanceToPlayer > maxDistanceFromPlayer)
                currentState = State.WaitingForPlayer;
            else if (currentState == State.WaitingForPlayer && distanceToPlayer <= resumeDistance)
                currentState = State.Guiding;
            else if (currentState != State.Guiding && currentState != State.WaitingForPlayer)
                currentState = State.Guiding;
        }
        else
        {
            currentState = State.Guiding;
        }

        if (currentState == State.WaitingForPlayer)
            FaceTarget(player.position); // espera olhando para o jogador
        else
            MoveTowards(guideTarget.position);
    }

    // ---------- Utilidades ----------

    private void ApplyGravity()
    {
        if (controller.isGrounded && velocity.y < 0f)
            velocity.y = -2f;

        velocity.y += gravity * Time.deltaTime;
        controller.Move(new Vector3(0f, velocity.y, 0f) * Time.deltaTime);
    }

    private float HorizontalDistance(Vector3 point)
    {
        Vector3 d = point - transform.position;
        d.y = 0f;
        return d.magnitude;
    }

    private void MoveTowards(Vector3 destination)
    {
        Vector3 direction = destination - transform.position;
        direction.y = 0f;
        if (direction.sqrMagnitude < 0.0001f) return;

        direction.Normalize();
        RotateTowards(direction);
        controller.Move(direction * (moveSpeed * Time.deltaTime));
    }

    private void FaceTarget(Vector3 destination)
    {
        Vector3 direction = destination - transform.position;
        direction.y = 0f;
        if (direction.sqrMagnitude < 0.0001f) return;

        RotateTowards(direction.normalized);
    }

    private void RotateTowards(Vector3 direction)
    {
        float targetAngle = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
        float smoothedAngle = Mathf.LerpAngle(transform.eulerAngles.y, targetAngle, rotationSpeed * Time.deltaTime);
        transform.rotation = Quaternion.Euler(0f, smoothedAngle, 0f);
    }

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.yellow;
        Gizmos.DrawWireSphere(transform.position, chaseRadius);
        Gizmos.color = Color.red;
        Gizmos.DrawWireSphere(transform.position, stopChaseRadius);
        Gizmos.color = Color.cyan;
        Gizmos.DrawWireSphere(transform.position, talkRadius);

        Gizmos.color = Color.magenta;
        Gizmos.DrawWireSphere(new Vector3(refusePointXZ.x, transform.position.y, refusePointXZ.y), refuseTolerance);

        if (guideTarget != null)
        {
            Gizmos.color = Color.green;
            Gizmos.DrawLine(transform.position, guideTarget.position);
            Gizmos.DrawWireSphere(guideTarget.position, guideTolerance);
        }
    }
}
