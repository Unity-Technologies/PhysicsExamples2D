using System.Collections.Generic;

using Unity.U2D.Physics;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Builds a sheet of cloth from small circles, each held to its neighbors by distance joints, and blows a gusting wind through it.
/// Every particle is one Physics Pose with a Physics Area Circle, and every link is a Physics Constraint Distance on the later of the two particles it joins.
/// </summary>
/// <remarks>
/// The links to the neighbors across and down set how far the cloth stretches, and the links across each square's diagonals set how easily it shears.
/// While tearing is on, dragging erases the particles under the pointer, along with their links and the shear links of every square they were a corner of.
/// </remarks>
public sealed class ClothContents : MonoBehaviour
{
    /// <summary>
    /// Where the cloth is held.
    /// </summary>
    public enum PinMode
    {
        /// <summary>
        /// The cloth hangs from its two top corners.
        /// </summary>
        Corners,

        /// <summary>
        /// The cloth flies as a flag from its left edge.
        /// </summary>
        Flag,

        /// <summary>
        /// The cloth hangs from its top edge.
        /// </summary>
        Hanging
    }

    /// <summary>
    /// The strongest wind the controls allow, in meters per second.
    /// </summary>
    /// <remarks>
    /// Each particle is light, so a much stronger wind, with a full gust on top, pushes it faster than the links can hold it and the cloth breaks apart.
    /// </remarks>
    public const float MaxWindSpeed = 6f;

    /// <summary>
    /// The strongest gust the controls allow, which swings the wind up to twice the gust angle and varies its speed by up to twice the gust speed change.
    /// </summary>
    public const float MaxGust = 2f;

    /// <summary>
    /// Destroys the current cloth and builds a new one with the current layout and settings.
    /// </summary>
    public void Rebuild()
    {
        Clear();

        if (m_ParticlePrefab == null)
            return;

        var origin = new Vector2(-(m_Columns - 1) * 0.5f * ParticleSpacing, TopEdgeHeight);
        m_ShearLinks = new PhysicsConstraintDistance[(m_Columns - 1) * (m_Rows - 1) * 2];

        for (var row = 0; row < m_Rows; ++row)
        {
            for (var column = 0; column < m_Columns; ++column)
            {
                var position = origin + new Vector2(column, -row) * ParticleSpacing;
                var particle = Instantiate(m_ParticlePrefab, new Vector3(position.x, position.y, 0f), Quaternion.identity);

                var pose = particle.GetComponent<PhysicsPose>();
                var definition = pose.definition;
                definition.type = IsPinned(column, row) ? PhysicsBody.BodyType.Static : PhysicsBody.BodyType.Dynamic;
                pose.definition = definition;

                // Each particle is linked back to the neighbors already built, which is the one to its left, the one above it, and the two diagonally above it.
                // A diagonal link is stored with its square, named by the square's top-left particle, so the eraser can find it.
                if (column > 0)
                    m_StretchLinks.Add(AddLink(particle, ParticlePose(column - 1, row), pose, true));

                if (row > 0)
                    m_StretchLinks.Add(AddLink(particle, ParticlePose(column, row - 1), pose, true));

                if (row > 0 && column > 0)
                    m_ShearLinks[SquareIndex(column - 1, row - 1) * 2] = AddLink(particle, ParticlePose(column - 1, row - 1), pose, false);

                if (row > 0 && column < m_Columns - 1)
                    m_ShearLinks[SquareIndex(column, row - 1) * 2 + 1] = AddLink(particle, ParticlePose(column + 1, row - 1), pose, false);

                // The particle and its links are built as it is activated, after the neighbors its links join it to.
                particle.SetActive(true);

                m_ParticleIndices.Add(pose.body, m_Poses.Count);
                m_Poses.Add(pose);
                m_Shapes.Add(particle.GetComponent<PhysicsArea>().shape);
            }
        }
    }

    /// <summary>
    /// Destroys every particle of the cloth, along with its links.
    /// </summary>
    public void Clear()
    {
        foreach (var pose in m_Poses)
        {
            if (pose != null)
                DestroyNow(pose.gameObject);
        }

        m_Poses.Clear();
        m_Shapes.Clear();
        m_StretchLinks.Clear();
        m_ShearLinks = null;
        m_ParticleIndices.Clear();
        m_WindTime = 0f;
        m_Erasing = false;
    }

    /// <summary>
    /// Turns every pinned particle that has not been erased into a dynamic one so the whole cloth falls.
    /// </summary>
    /// <remarks>
    /// Calling <see cref="Rebuild"/> puts the pins back.
    /// </remarks>
    public void ReleasePins()
    {
        foreach (var pose in m_Poses)
        {
            if (pose == null || pose.definition.type != PhysicsBody.BodyType.Static)
                continue;

            var definition = pose.definition;
            definition.type = PhysicsBody.BodyType.Dynamic;
            pose.definition = definition;
            pose.ApplyDefinition();
        }
    }

    /// <summary>
    /// Where the cloth is held.
    /// Changing this does not rebuild the cloth until <see cref="Rebuild"/> is called.
    /// </summary>
    public PinMode pinMode
    {
        get => m_PinMode;
        set => m_PinMode = value;
    }

    /// <summary>
    /// How many particles the cloth is across.
    /// Changing this does not rebuild the cloth until <see cref="Rebuild"/> is called.
    /// </summary>
    public int columns
    {
        get => m_Columns;
        set => m_Columns = value;
    }

    /// <summary>
    /// How many particles the cloth is down.
    /// Changing this does not rebuild the cloth until <see cref="Rebuild"/> is called.
    /// </summary>
    public int rows
    {
        get => m_Rows;
        set => m_Rows = value;
    }

    /// <summary>
    /// The spring frequency of the links to the neighbors across and down, in cycles per second, which sets how far the cloth stretches.
    /// </summary>
    public float stretchStiffness
    {
        get => m_StretchStiffness;
        set
        {
            m_StretchStiffness = value;
            UpdateLinks();
        }
    }

    /// <summary>
    /// The spring frequency of the links across each square's diagonals, in cycles per second, which sets how easily the cloth shears.
    /// Zero leaves the cloth free to shear like a net.
    /// </summary>
    public float shearStiffness
    {
        get => m_ShearStiffness;
        set
        {
            m_ShearStiffness = value;
            UpdateLinks();
        }
    }

    /// <summary>
    /// How quickly every link's spring stops oscillating, where zero never settles and one settles without overshooting.
    /// </summary>
    public float damping
    {
        get => m_Damping;
        set
        {
            m_Damping = value;
            UpdateLinks();
        }
    }

    /// <summary>
    /// The length, as a multiple of its rest length, at which a stretch link's limit stops it stretching however soft its spring is.
    /// </summary>
    public float maxStretch
    {
        get => m_MaxStretch;
        set
        {
            m_MaxStretch = value;
            UpdateLinks();
        }
    }

    /// <summary>
    /// How fast the wind blows from the left, in meters per second, clamped to <see cref="MaxWindSpeed"/>.
    /// </summary>
    public float windSpeed
    {
        get => m_WindSpeed;
        set => m_WindSpeed = Mathf.Clamp(value, 0f, MaxWindSpeed);
    }

    /// <summary>
    /// How much the wind swings and varies as gusts travel through the cloth, clamped to <see cref="MaxGust"/>.
    /// </summary>
    public float gust
    {
        get => m_Gust;
        set => m_Gust = Mathf.Clamp(value, 0f, MaxGust);
    }

    /// <summary>
    /// Whether dragging erases the particles under the pointer instead of pulling the cloth.
    /// The camera's own dragging and panning are off while it is on, since the eraser takes the left mouse button.
    /// </summary>
    public bool tearing
    {
        get => m_Tearing;
        set
        {
            m_Tearing = value;
            m_Erasing = false;

            if (m_CameraManipulator != null)
                m_CameraManipulator.DisableManipulators = value;
        }
    }

    private void OnEnable()
    {
        if (m_CameraManipulator != null)
            m_CameraManipulator.DisableManipulators = m_Tearing;

        PhysicsEvents.PreSimulate += ApplyWind;
    }

    private void OnDisable()
    {
        PhysicsEvents.PreSimulate -= ApplyWind;

        if (m_CameraManipulator != null)
            m_CameraManipulator.DisableManipulators = false;
    }

    private void Start() => Rebuild();

    // Runs the eraser while tearing is on, then draws every stretch link, colored from relaxed to fully stretched, so the stiffness settings can be seen as well as felt.
    private void Update()
    {
        var world = PhysicsWorld.defaultWorld;

        if (m_Tearing)
            Erase(world);

        foreach (var link in m_StretchLinks)
        {
            if (link == null || !link.hasJoint)
                continue;

            var joint = link.GetJoint();
            var stretch = Mathf.InverseLerp(1f, FullStretchDrawRatio, joint.currentDistance / joint.distance);
            world.DrawLine(joint.bodyA.position, joint.bodyB.position, Color.Lerp(RelaxedColor, StretchedColor, stretch));
        }
    }

    // Applies the wind to every particle that is free to move.
    // The wind's angle and speed vary along a wave that travels through the cloth, because the same push on every particle would only tilt the cloth, as gravity does, and never ripple it.
    private void ApplyWind(PhysicsWorld world, float deltaTime)
    {
        if (!world.isDefaultWorld || m_WindSpeed <= 0f)
            return;

        m_WindTime += deltaTime;

        foreach (var shape in m_Shapes)
        {
            // Wind can only be applied to a dynamic body, so the pinned particles are skipped along with the erased ones.
            if (!shape.isValid)
                continue;

            var body = shape.body;
            if (body.type != PhysicsBody.BodyType.Dynamic)
                continue;

            var position = body.position;
            var phase = position.x * GustWaveNumber + position.y * GustRowPhase - m_WindTime * GustAngularFrequency;
            var angle = m_Gust * MaxGustAngle * Mathf.Sin(phase) * Mathf.Deg2Rad;
            var speed = Mathf.Clamp(m_WindSpeed * (1f + m_Gust * MaxGustSpeedChange * Mathf.Sin(phase * GustSpeedPhaseScale + GustSpeedPhaseOffset)), 0f, MaxGustWindSpeed);

            var windInput = new PhysicsBody.WindInput { force = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * speed, drag = 1f, lift = 0f };
            shape.ApplyWind(windInput);
        }
    }

    // Erases every particle the pointer passes over while the left mouse button is held, and draws the eraser at the pointer.
    // Erasing starts only when the button is pressed away from the menus, so dragging a slider across the cloth erases nothing.
    private void Erase(PhysicsWorld world)
    {
        var currentMouse = Mouse.current;
        if (currentMouse == null || m_CameraManipulator == null)
            return;

        var position = m_CameraManipulator.ManipulatorActionPosition;
        world.DrawCircle(position, EraserRadius, EraserColor);

        if (currentMouse.leftButton.wasPressedThisFrame && !m_CameraManipulator.IsPointerOverUI())
        {
            m_Erasing = true;
            m_LastEraserPosition = position;
        }

        if (!currentMouse.leftButton.isPressed)
            m_Erasing = false;

        if (!m_Erasing)
            return;

        // The eraser sweeps from where the pointer was in the last frame, so a fast stroke erases every particle along its path and not only those it lands on.
        // A pointer that has moved no further than the shortest edge a capsule allows erases around its position alone.
        var minEdgeLength = PhysicsWorld.minEdgeLength;
        using var hits = (position - m_LastEraserPosition).sqrMagnitude > minEdgeLength * minEdgeLength
            ? world.OverlapGeometry(new CapsuleGeometry { center1 = m_LastEraserPosition, center2 = position, radius = EraserRadius }, PhysicsQuery.QueryFilter.Everything)
            : world.OverlapGeometry(new CircleGeometry { center = position, radius = EraserRadius }, PhysicsQuery.QueryFilter.Everything);

        m_LastEraserPosition = position;

        // Only a particle's body is in the index lookup, so anything else the query finds, such as the ground, is skipped.
        foreach (var hit in hits)
        {
            if (m_ParticleIndices.TryGetValue(hit.shape.body, out var particleIndex))
                EraseParticle(particleIndex);
        }
    }

    // Destroys a particle and every link attached to it.
    // A square of four particles is no longer cloth once one of its corners is gone, so its two shear links are destroyed too.
    // Without that, particles around the hole would stay held by a lone shear link, which is not drawn and leaves them swinging with no visible link.
    private void EraseParticle(int particleIndex)
    {
        var pose = m_Poses[particleIndex];
        var column = particleIndex % m_Columns;
        var row = particleIndex / m_Columns;

        // The particle is a corner of up to four squares, the ones above and below it on each side.
        for (var squareRow = Mathf.Max(row - 1, 0); squareRow <= Mathf.Min(row, m_Rows - 2); ++squareRow)
        {
            for (var squareColumn = Mathf.Max(column - 1, 0); squareColumn <= Mathf.Min(column, m_Columns - 2); ++squareColumn)
            {
                var shearIndex = SquareIndex(squareColumn, squareRow) * 2;
                DestroyLink(shearIndex);
                DestroyLink(shearIndex + 1);
            }
        }

        // Destroying the particle also destroys its body, its shape and its own links, and every link on a neighbor that joins it loses its joint.
        // Those links are left in their lists, where they read as destroyed or jointless and are skipped.
        m_ParticleIndices.Remove(pose.body);
        m_Poses[particleIndex] = null;
        DestroyNow(pose.gameObject);
    }

    // Destroys one of the shear links, unless it has already gone with one of its particles.
    private void DestroyLink(int shearIndex)
    {
        var link = m_ShearLinks[shearIndex];
        m_ShearLinks[shearIndex] = null;

        if (link == null)
            return;

        // Disabling the link destroys its joint now, rather than at the end of the frame when the component itself goes.
        link.enabled = false;
        Destroy(link);
    }

    // Writes the current spring and limit settings onto every link that still has a joint.
    private void UpdateLinks()
    {
        foreach (var link in m_StretchLinks)
            UpdateLink(link, true);

        if (m_ShearLinks == null)
            return;

        foreach (var link in m_ShearLinks)
            UpdateLink(link, false);
    }

    // Writes the current settings onto one link and applies them to its joint, which wakes the two particles so the change shows straight away.
    // A link that lost its joint when a particle was erased is skipped, since applying its definition would try to build the joint again.
    private void UpdateLink(PhysicsConstraintDistance link, bool isStretchLink)
    {
        if (link == null || !link.hasJoint)
            return;

        link.definition = WriteSettings(link.definition, isStretchLink);
        link.ApplyDefinition();
    }

    // Adds a link to a particle that is not yet active, joining the center of a neighbor already built to the center of the particle.
    private PhysicsConstraintDistance AddLink(GameObject particle, PhysicsPose neighbor, PhysicsPose pose, bool isStretchLink)
    {
        var link = particle.AddComponent<PhysicsConstraintDistance>();
        link.source = PhysicsConstraint.PoseSource.Custom;
        link.poseA = neighbor;
        link.poseB = pose;

        var definition = link.definition;
        definition.autoAnchorA = false;
        definition.autoAnchorB = false;
        definition.autoDistance = false;
        definition.localAnchorA = PhysicsTransform.identity;
        definition.localAnchorB = PhysicsTransform.identity;
        definition.distance = isStretchLink ? ParticleSpacing : ParticleSpacing * Mathf.Sqrt(2f);
        definition.enableSpring = true;
        definition.collideConnected = false;
        link.definition = WriteSettings(definition, isStretchLink);

        return link;
    }

    // Returns the specified definition with the settings the controls expose written onto it.
    // Only a stretch link has a limit, which stops it stretching past the max stretch however soft its spring is.
    private PhysicsDistanceJointDefinition WriteSettings(PhysicsDistanceJointDefinition definition, bool isStretchLink)
    {
        definition.springFrequency = isStretchLink ? m_StretchStiffness : m_ShearStiffness;
        definition.springDamping = m_Damping;
        definition.enableLimit = isStretchLink;
        definition.minDistanceLimit = 0f;
        definition.maxDistanceLimit = isStretchLink ? ParticleSpacing * m_MaxStretch : 0f;

        return definition;
    }

    // Returns whether the particle at the given column and row is held in place by the current pin mode.
    private bool IsPinned(int column, int row)
    {
        return m_PinMode switch
        {
            PinMode.Corners => row == 0 && (column == 0 || column == m_Columns - 1),
            PinMode.Flag => column == 0,
            PinMode.Hanging => row == 0,
            _ => false
        };
    }

    // Returns the pose of an already built particle, from the particle lists, which are filled a row at a time from the top.
    private PhysicsPose ParticlePose(int column, int row) => m_Poses[row * m_Columns + column];

    // The index of a square of four particles, named by its top-left particle, among the squares, which are numbered a row at a time from the top.
    private int SquareIndex(int column, int row) => row * (m_Columns - 1) + column;

    // Deactivates an object before destroying it, so its body and joints are destroyed now rather than at the end of the frame.
    private static void DestroyNow(GameObject target)
    {
        target.SetActive(false);
        Destroy(target);
    }

    #region Internal

    // The cloth's layout in meters.
    // The cloth is the size of a bed sheet or a flag, because the time something takes to swing grows with its size, so a larger sheet moves with the slow sway of a sail.
    // The particle prefab's circle is sized to nearly touch its neighbors at this spacing, so the cloth can be grabbed anywhere.
    private const float ParticleSpacing = 0.1f;
    private const float TopEdgeHeight = 2f;

    // How far a link has to stretch, as a multiple of its rest length, to be drawn fully in the stretched color.
    private const float FullStretchDrawRatio = 1.25f;

    // The shape of the gust wave.
    // It travels left to right with a wavelength of about half the default cloth's width, passing any point a little more than once a second, and each row is a little out of step with the one above it.
    private const float GustWaveNumber = 5.25f;
    private const float GustRowPhase = 1.75f;
    private const float GustAngularFrequency = 8.5f;
    private const float GustSpeedPhaseScale = 0.5f;
    private const float GustSpeedPhaseOffset = 1.3f;
    private const float MaxGustAngle = 40f;
    private const float MaxGustSpeedChange = 0.5f;

    // The fastest the wind may blow at the peak of a gust, for the same reason the wind speed itself is limited.
    private const float MaxGustWindSpeed = MaxWindSpeed * 1.5f;

    // The eraser's size, which covers the gaps between neighboring particles so a stroke can't pass between them.
    private const float EraserRadius = ParticleSpacing * 0.5f;

    private static readonly Color RelaxedColor = Color.cornsilk;
    private static readonly Color StretchedColor = Color.orangeRed;
    private static readonly Color EraserColor = Color.gray;

    // The particle every point of the cloth is built from, and the camera whose dragging the eraser takes over.
    [SerializeField]
    private GameObject m_ParticlePrefab;

    [SerializeField]
    private CameraManipulator m_CameraManipulator;

    // The control values.
    [SerializeField]
    private PinMode m_PinMode = PinMode.Corners;

    [SerializeField]
    [Range(4, 40)]
    private int m_Columns = 24;

    [SerializeField]
    [Range(4, 25)]
    private int m_Rows = 18;

    [SerializeField]
    [Range(1f, 60f)]
    private float m_StretchStiffness = 30f;

    [SerializeField]
    [Range(0f, 60f)]
    private float m_ShearStiffness = 4f;

    [SerializeField]
    [Range(0f, 2f)]
    private float m_Damping = 0.5f;

    [SerializeField]
    [Range(1f, 2f)]
    private float m_MaxStretch = 1.1f;

    [SerializeField]
    [Range(0f, MaxWindSpeed)]
    private float m_WindSpeed = 2.5f;

    [SerializeField]
    [Range(0f, MaxGust)]
    private float m_Gust = 1f;

    [SerializeField]
    private bool m_Tearing = true;

    // The particles and links of the current cloth, rebuilt with it.
    // An erased particle leaves an empty slot, so every particle keeps the index its column and row give it.
    private readonly List<PhysicsPose> m_Poses = new();
    private readonly List<PhysicsShape> m_Shapes = new();
    private readonly List<PhysicsConstraintDistance> m_StretchLinks = new();
    private readonly Dictionary<PhysicsBody, int> m_ParticleIndices = new();

    // The two shear links of every square, in square order.
    private PhysicsConstraintDistance[] m_ShearLinks;

    // Whether a stroke of the eraser is under way, and where the pointer was at its last frame.
    private bool m_Erasing;
    private Vector2 m_LastEraserPosition;

    // The time the wind has been blowing, which moves the gust wave along.
    private float m_WindTime;

    #endregion
}
