using System;

using Unity.Collections;
using Unity.U2D.Physics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

// Run Tools > 2D > Physics > Rebuild Sandbox Registry after adding or renaming this class.
// The class is not named Cloth because that is the name of a built-in Unity component, which stops AddComponent from finding it by name.
[ExampleScene("Joints", "A sheet of cloth made of particles held together by Distance Joints.",
    Name = "Cloth",
    Purpose = "A sheet of small circles, each held to its neighbors by distance joints, behaving as cloth.\nIn 2D the sheet moves only within its own plane, so what makes it read as cloth is how far it stretches and how easily each square of four particles shears out of shape. The links to the neighbors across and down set the stretch, and the links across each square's diagonals set the shear. With no shear stiffness the sheet hangs like a net, and with more it holds together as a sheet.\nThe cloth is drawn as a textured sheet that bends with the particles, or as the particles themselves with each link drawn from pale to red as it stretches. It can hang from its two top corners, fly as a flag from its left edge, or hang from its top edge.",
    Controls = "Pin Mode: where the cloth is held, by its two top corners, along its left edge as a flag, or along its top edge.\nColumns and Rows: how many particles the cloth is across and down. The cloth is rebuilt when these or the pin mode change.\nStretch Stiffness and Shear Stiffness: the spring frequency of the stretch and shear links. Zero shear stiffness leaves the sheet free to shear like a net.\nDamping: how quickly the springs stop oscillating, where one settles without overshooting.\nMax Stretch: the length, as a multiple of its rest length, at which a stretch link's limit stops it stretching however soft its spring is. A heavy load, such as strong wind on a wide cloth, can still pull a link past it.\nWind Speed and Gust: the wind blowing from the left, and how much it swings and varies as gusts travel through the cloth. The wind also slows each particle as it moves against the air.\nRender: draws the cloth as a textured sheet stretched across the particles, leaving out every square that has lost a corner. With it off, the particles and links are drawn instead.\nTearing: dragging erases the particles under the pointer instead of pulling the cloth, along with their links and the shear links of every square they were a corner of. Panning the camera is off while it is on.\nRelease: drops the pins so the cloth falls. Reset puts them back.\nWith Tearing off, drag any part of the cloth to pull it.")]
public sealed class JointCloth : SandboxExampleBehaviour
{
    #region Overrides

    /// <summary>
    /// Subscribes to the simulation event that applies the wind, and sets up the Release button.
    /// </summary>
    protected override void OnExampleEnable()
    {
        // The links are drawn by this example, colored by how far each is stretched, so the automatic joint drawing is turned off.
        SandboxManager.SetOverrideDrawOptions(overridenOptions: PhysicsWorld.DrawOptions.AllJoints, fixedOptions: PhysicsWorld.DrawOptions.Off);

        // The particles are drawn by their state rather than in random colors, so the stretch colors of the links stand out.
        SandboxManager.SetOverrideColorShapeState(true);

        m_ReleaseButton = SandboxManager.ControlsMenu[0];
        m_ReleaseButton.Set("Release");
        m_ReleaseButton.button.clickable.clicked += ReleasePins;

        // The eraser takes the left mouse button while tearing is on, so the camera's own dragging and panning are turned off with it.
        CameraManipulator.DisableManipulators = m_Tearing;

        m_Bodies = new NativeList<PhysicsBody>(Allocator.Persistent);
        m_Shapes = new NativeList<PhysicsShape>(Allocator.Persistent);
        m_StretchJoints = new NativeList<PhysicsDistanceJoint>(Allocator.Persistent);
        m_ShearJoints = new NativeList<PhysicsDistanceJoint>(Allocator.Persistent);

        m_ClothRenderer = new ClothRenderer(((JointClothData)ExampleData).clothMaterial);

        PhysicsEvents.PreSimulate += ApplyWind;
    }

    /// <summary>
    /// Unsubscribes from the simulation event, gives the mouse back to the camera, and releases the lists of particles and links.
    /// </summary>
    protected override void OnExampleDisable()
    {
        PhysicsEvents.PreSimulate -= ApplyWind;

        m_ReleaseButton.button.clickable.clicked -= ReleasePins;
        CameraManipulator.DisableManipulators = false;

        if (m_Bodies.IsCreated)
            m_Bodies.Dispose();

        if (m_Shapes.IsCreated)
            m_Shapes.Dispose();

        if (m_StretchJoints.IsCreated)
            m_StretchJoints.Dispose();

        if (m_ShearJoints.IsCreated)
            m_ShearJoints.Dispose();

        m_ClothRenderer?.Dispose();
        m_ClothRenderer = null;
    }

    /// <summary>
    /// Adds the cloth's controls.
    /// The layout controls rebuild the cloth, and every other control changes the existing particles and links so the cloth can be tuned while it moves.
    /// </summary>
    protected override void SetupOptions()
    {
        // Layout.
        AddEnum("Pin Mode", m_PinMode, value => m_PinMode = value, rebuild: true);
        AddSliderInt("Columns", m_Columns, 4, 40, value => m_Columns = value, rebuild: true);
        AddSliderInt("Rows", m_Rows, 4, 25, value => m_Rows = value, rebuild: true);

        // Springs.
        AddSlider("Stretch Stiffness", m_StretchFrequency, 1f, 60f, value =>
        {
            m_StretchFrequency = value;
            UpdateLinks();
        });

        AddSlider("Shear Stiffness", m_ShearFrequency, 0f, 60f, value =>
        {
            m_ShearFrequency = value;
            UpdateLinks();
        });

        AddSlider("Damping", m_SpringDamping, 0f, 2f, value =>
        {
            m_SpringDamping = value;
            UpdateLinks();
        });

        AddSlider("Max Stretch", m_MaxStretch, 1f, 2f, value =>
        {
            m_MaxStretch = value;
            UpdateLinks();
        });

        // Wind.
        AddSlider("Wind Speed", m_WindSpeed, 0f, MaxWindSpeed, value => m_WindSpeed = value);
        AddSlider("Gust", m_Gust, 0f, MaxGust, value => m_Gust = value);

        // Rendering.
        AddToggle("Render", m_Rendering, value =>
        {
            m_Rendering = value;
            UpdateParticleDrawing();
        });

        // Tearing.
        AddToggle("Tearing", m_Tearing, value =>
        {
            m_Tearing = value;
            m_Erasing = false;
            CameraManipulator.DisableManipulators = value;
        });
    }

    /// <summary>
    /// Builds the ground and a grid of particles, pins the particles the pin mode asks for, and links every particle to its neighbors.
    /// </summary>
    protected override void SetupScene()
    {
        m_Bodies.Clear();
        m_Shapes.Clear();
        m_StretchJoints.Clear();
        m_ShearJoints.Clear();
        m_WindTime = 0f;
        m_Erasing = false;

        var world = World;

        // Ground.
        // It is a closed box, a floor and a roof with a wall at each end, so particles torn free, a released cloth, or pieces cut loose and blown up by a strong wind stay in view.
        {
            var groundDefinition = new PhysicsBodyDefinition { type = PhysicsBody.BodyType.Static };
            var groundBody = world.CreateBody(groundDefinition);
            var shapeDefinition = PhysicsShapeDefinition.defaultDefinition;

            var floorLeft = new Vector2(-GroundHalfWidth, GroundHeight);
            var floorRight = new Vector2(GroundHalfWidth, GroundHeight);
            var wallRise = new Vector2(0f, GroundWallHeight);

            groundBody.CreateShape(new SegmentGeometry { point1 = floorLeft, point2 = floorRight }, shapeDefinition);
            groundBody.CreateShape(new SegmentGeometry { point1 = floorLeft + wallRise, point2 = floorLeft }, shapeDefinition);
            groundBody.CreateShape(new SegmentGeometry { point1 = floorRight, point2 = floorRight + wallRise }, shapeDefinition);
            groundBody.CreateShape(new SegmentGeometry { point1 = floorRight + wallRise, point2 = floorLeft + wallRise }, shapeDefinition);
        }

        // Particles.
        {
            var origin = new Vector2(-(m_Columns - 1) * 0.5f * ParticleSpacing, TopEdgeHeight);
            // Rotation is locked because a particle's links are anchored at its center, so nothing would stop it spinning in place.
            // There is no damping, because the wind already slows each particle against the moving air.
            var bodyDefinition = new PhysicsBodyDefinition { linearDamping = 0f, constraints = PhysicsBody.BodyConstraints.Rotation };
            // The particles are only drawn while the cloth isn't rendered as a sheet, which would otherwise be hidden under them.
            var shapeDefinition = new PhysicsShapeDefinition { density = ParticleDensity, worldDrawing = !m_Rendering };
            var circleGeometry = new CircleGeometry { radius = ParticleRadius };

            for (var row = 0; row < m_Rows; ++row)
            {
                for (var column = 0; column < m_Columns; ++column)
                {
                    bodyDefinition.type = IsPinned(column, row) ? PhysicsBody.BodyType.Static : PhysicsBody.BodyType.Dynamic;
                    bodyDefinition.position = origin + new Vector2(column, -row) * ParticleSpacing;
                    var body = world.CreateBody(bodyDefinition);

                    // The body carries its particle index so the eraser can find the particle from the shape its query returns.
                    body.userData = new PhysicsUserData { intValue = m_Bodies.Length };

                    shapeDefinition.surfaceMaterial.customColor = ShapeColor;
                    m_Shapes.Add(body.CreateShape(circleGeometry, shapeDefinition));
                    m_Bodies.Add(body);
                }
            }

            m_ClothRenderer.Build(m_Columns, m_Rows, m_Bodies.AsArray());
        }

        // Links.
        {
            var stretchDefinition = CreateLinkDefinition(ParticleSpacing);
            stretchDefinition.springFrequency = m_StretchFrequency;
            stretchDefinition.enableLimit = true;
            stretchDefinition.minDistanceLimit = 0f;
            stretchDefinition.maxDistanceLimit = ParticleSpacing * m_MaxStretch;

            var shearDefinition = CreateLinkDefinition(ParticleSpacing * Mathf.Sqrt(2f));
            shearDefinition.springFrequency = m_ShearFrequency;

            // Each particle is linked back to the neighbors already created, which is the one to its left and the one above it.
            for (var row = 0; row < m_Rows; ++row)
            {
                for (var column = 0; column < m_Columns; ++column)
                {
                    var body = m_Bodies[ParticleIndex(column, row)];

                    if (column > 0)
                        m_StretchJoints.Add(CreateLink(world, stretchDefinition, m_Bodies[ParticleIndex(column - 1, row)], body));

                    if (row > 0)
                        m_StretchJoints.Add(CreateLink(world, stretchDefinition, m_Bodies[ParticleIndex(column, row - 1)], body));
                }
            }

            // Each square of four neighboring particles is crossed by two shear links, stored as a pair in square order so the eraser can find them.
            for (var row = 0; row < m_Rows - 1; ++row)
            {
                for (var column = 0; column < m_Columns - 1; ++column)
                {
                    m_ShearJoints.Add(CreateLink(world, shearDefinition, m_Bodies[ParticleIndex(column, row)], m_Bodies[ParticleIndex(column + 1, row + 1)]));
                    m_ShearJoints.Add(CreateLink(world, shearDefinition, m_Bodies[ParticleIndex(column + 1, row)], m_Bodies[ParticleIndex(column, row + 1)]));
                }
            }
        }
    }

    /// <summary>
    /// The camera's orthographic size, which fits the largest cloth and the floor below it.
    /// </summary>
    protected override float CameraSize => 2.8f;

    /// <summary>
    /// The camera's position, centered between the cloth's top edge and the floor.
    /// </summary>
    protected override Vector2 CameraPosition => new(0f, -0.2f);

    #endregion

    // Runs the eraser while tearing is on.
    // While the cloth isn't rendered as a sheet, it also draws every stretch link, colored from relaxed to fully stretched, so the stiffness settings can be seen as well as felt.
    private void Update()
    {
        var world = World;

        if (m_Tearing)
            Erase(world);

        if (m_Rendering)
            return;

        foreach (var joint in m_StretchJoints)
        {
            if (!joint.isValid)
                continue;

            var stretch = Mathf.InverseLerp(1f, FullStretchDrawRatio, joint.currentDistance / joint.distance);
            world.DrawLine(joint.bodyA.position, joint.bodyB.position, Color.Lerp(RelaxedColor, StretchedColor, stretch));
        }
    }

    // Renders the cloth as a sheet once the particles have moved for the frame.
    // It runs while the world is paused too, so the sheet stays on screen.
    private void LateUpdate()
    {
        if (m_Rendering)
            m_ClothRenderer.Render(World);
    }

    // Shows the particles only while the cloth isn't rendered as a sheet.
    private void UpdateParticleDrawing()
    {
        foreach (var shape in m_Shapes)
        {
            if (shape.isValid)
                shape.worldDrawing = !m_Rendering;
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
        if (currentMouse == null)
            return;

        var position = (Vector2)CameraManipulator.Camera.ScreenToWorldPoint(currentMouse.position.ReadValue());
        world.DrawCircle(position, EraserRadius, EraserColor);

        if (currentMouse.leftButton.wasPressedThisFrame && !CameraManipulator.IsPointerOverUI())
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

        foreach (var hit in hits)
        {
            // Only a particle carries its own index in its user data, so anything else the query finds, such as the ground, is skipped.
            var body = hit.shape.body;
            var particleIndex = body.userData.intValue;
            if (particleIndex < m_Bodies.Length && m_Bodies[particleIndex] == body)
                EraseParticle(particleIndex);
        }
    }

    // Destroys a particle and every link attached to it.
    // A square of four particles is no longer cloth once one of its corners is gone, so its two shear links are destroyed too.
    // Without that, particles around the hole would stay held by a lone shear link, which is not drawn and leaves them swinging with no visible link.
    private void EraseParticle(int particleIndex)
    {
        var column = particleIndex % m_Columns;
        var row = particleIndex / m_Columns;

        // The particle is a corner of up to four squares, the ones above and below it on each side.
        for (var squareRow = Mathf.Max(row - 1, 0); squareRow <= Mathf.Min(row, m_Rows - 2); ++squareRow)
        {
            for (var squareColumn = Mathf.Max(column - 1, 0); squareColumn <= Mathf.Min(column, m_Columns - 2); ++squareColumn)
            {
                var shearIndex = SquareIndex(squareColumn, squareRow) * 2;
                DestroyLink(m_ShearJoints[shearIndex]);
                DestroyLink(m_ShearJoints[shearIndex + 1]);
            }
        }

        // Destroying the body also destroys its shape and its stretch links, which are left in their lists, where they read as invalid and are skipped.
        m_Bodies[particleIndex].Destroy();
    }

    // Destroys a link unless it has already gone with one of its particles.
    private static void DestroyLink(PhysicsDistanceJoint joint)
    {
        if (joint.isValid)
            joint.Destroy();
    }

    // Turns every pinned particle that has not been erased into a dynamic one so the whole cloth falls.
    private void ReleasePins()
    {
        foreach (var body in m_Bodies)
        {
            if (body.isValid && body.type == PhysicsBody.BodyType.Static)
                body.type = PhysicsBody.BodyType.Dynamic;
        }
    }

    // Applies the current spring and limit settings to every link that has not been erased.
    private void UpdateLinks()
    {
        foreach (var joint in m_StretchJoints)
        {
            if (!joint.isValid)
                continue;

            joint.springFrequency = m_StretchFrequency;
            joint.springDamping = m_SpringDamping;
            joint.maxDistanceLimit = ParticleSpacing * m_MaxStretch;
            joint.WakeBodies();
        }

        foreach (var joint in m_ShearJoints)
        {
            if (!joint.isValid)
                continue;

            joint.springFrequency = m_ShearFrequency;
            joint.springDamping = m_SpringDamping;
            joint.WakeBodies();
        }
    }

    // Creates a distance joint between two particles, anchored at their centers.
    private static PhysicsDistanceJoint CreateLink(PhysicsWorld world, PhysicsDistanceJointDefinition definition, PhysicsBody bodyA, PhysicsBody bodyB)
    {
        definition.bodyA = bodyA;
        definition.bodyB = bodyB;

        return world.CreateJoint(definition);
    }

    // Creates the settings shared by the stretch and shear links, a spring of the given rest length between the two particle centers.
    private PhysicsDistanceJointDefinition CreateLinkDefinition(float restLength)
    {
        return new PhysicsDistanceJointDefinition
        {
            autoAnchorA = false,
            autoAnchorB = false,
            autoDistance = false,
            localAnchorA = PhysicsTransform.identity,
            localAnchorB = PhysicsTransform.identity,
            distance = restLength,
            enableSpring = true,
            springDamping = m_SpringDamping,
            collideConnected = false
        };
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

    // The index of a particle in the particle lists, which are filled a row at a time from the top.
    private int ParticleIndex(int column, int row) => row * m_Columns + column;

    // The index of a square of four particles, named by its top-left particle, among the squares, which are numbered a row at a time from the top.
    private int SquareIndex(int column, int row) => row * (m_Columns - 1) + column;

    #region Internal

    // Where the cloth is held.
    private enum PinMode
    {
        Corners,
        Flag,
        Hanging
    }

    // The cloth's layout in meters.
    // The cloth is the size of a bed sheet or a flag, because the time something takes to swing grows with its size, so a larger sheet moves with the slow sway of a sail.
    // The particles nearly touch so that the cloth can be grabbed anywhere, since dragging picks a body by the shape under the pointer.
    private const float ParticleSpacing = 0.1f;
    private const float ParticleRadius = ParticleSpacing * 0.45f;

    // How heavy each particle is for its size.
    // Gravity and the springs move the cloth the same whatever its weight, but the wind pushes on a particle's width, so a particle this small has to be dense or the wind's drag overwhelms it and the cloth breaks apart.
    private const float ParticleDensity = 5f;

    // Where the cloth and the box around it sit in the world.
    // The box lies inside the default view, its floor clear of the menus at the bottom edge and its roof just inside the top edge.
    private const float TopEdgeHeight = 2f;
    private const float GroundHeight = -2.5f;
    private const float GroundHalfWidth = 3.5f;
    private const float GroundWallHeight = 5.05f;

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

    // The strongest wind the controls allow.
    // Each particle is light, so a much stronger wind, with a full gust on top, pushes it faster than the links can hold it and the cloth breaks apart.
    private const float MaxWindSpeed = 6f;

    // The strongest gust the controls allow, which swings the wind up to twice the gust angle and varies its speed by up to twice the gust speed change.
    private const float MaxGust = 2f;

    // The fastest the wind may blow at the peak of a gust, for the same reason the wind speed itself is limited.
    private const float MaxGustWindSpeed = MaxWindSpeed * 1.5f;

    // The eraser's size, which covers the gaps between neighboring particles so a stroke can't pass between them.
    private const float EraserRadius = ParticleSpacing * 0.5f;

    private static readonly Color RelaxedColor = Color.cornsilk;
    private static readonly Color StretchedColor = Color.orangeRed;
    private static readonly Color EraserColor = Color.gray;

    // The control values.
    private PinMode m_PinMode = PinMode.Corners;
    private int m_Columns = 24;
    private int m_Rows = 18;
    private float m_StretchFrequency = 30f;
    private float m_ShearFrequency = 4f;
    private float m_SpringDamping = 0.5f;
    private float m_MaxStretch = 1.1f;
    private float m_WindSpeed = 1.5f;
    private float m_Gust = 1.5f;
    private bool m_Rendering = true;
    private bool m_Tearing = true;

    // The particles and links of the current cloth, rebuilt with it.
    private NativeList<PhysicsBody> m_Bodies;
    private NativeList<PhysicsShape> m_Shapes;
    private NativeList<PhysicsDistanceJoint> m_StretchJoints;
    private NativeList<PhysicsDistanceJoint> m_ShearJoints;

    // Whether a stroke of the eraser is under way, and where the pointer was at its last frame.
    private bool m_Erasing;
    private Vector2 m_LastEraserPosition;

    // The time the wind has been blowing, which moves the gust wave along.
    private float m_WindTime;

    private ControlsMenu.CustomButton m_ReleaseButton;

    // Draws the cloth as a textured sheet while rendering is on.
    private ClothRenderer m_ClothRenderer;

    #endregion

    #region Rendering Only

    // Draws the cloth as a textured sheet that bends with the particles, with a vertex at each particle and two triangles across each square of four.
    // It reads only the particles, so the cloth's physics needs no knowledge of how it is drawn.
    // A square is drawn while all four of its corners remain, so the sheet tears wherever the particles are erased.
    private sealed class ClothRenderer : IDisposable
    {
        public ClothRenderer(Material material)
        {
            m_Mesh = new Mesh { name = "Cloth" };
            m_Mesh.MarkDynamic();
            m_RenderParams = new RenderParams(material);
        }

        // Releases the sheet's mesh and buffers.
        public void Dispose()
        {
            UnityEngine.Object.Destroy(m_Mesh);
            DisposeBuffers();
        }

        // Lays the sheet out for a new cloth of the given size, with the texture stretched once across the whole grid.
        // The bodies are the particles a row at a time from the top, and are kept so their positions can be read together each frame.
        public void Build(int columns, int rows, NativeArray<PhysicsBody> bodies)
        {
            m_Columns = columns;
            m_Rows = rows;

            DisposeBuffers();
            var particleCount = columns * rows;
            m_Bodies = new NativeArray<PhysicsBody>(bodies, Allocator.Persistent);
            m_Remaining = new NativeArray<bool>(particleCount, Allocator.Persistent);
            m_Positions = new NativeArray<Vector3>(particleCount, Allocator.Persistent);
            m_Triangles = new NativeArray<ushort>((columns - 1) * (rows - 1) * 6, Allocator.Persistent);

            // Particles are numbered a row at a time from the top, so the first row takes the top of the texture.
            var uvs = new NativeArray<Vector2>(particleCount, Allocator.Temp);
            var colors = new NativeArray<Color32>(particleCount, Allocator.Temp);

            for (var row = 0; row < rows; ++row)
            {
                for (var column = 0; column < columns; ++column)
                {
                    var particleIndex = row * columns + column;
                    uvs[particleIndex] = new Vector2(column / (columns - 1f), 1f - row / (rows - 1f));
                    colors[particleIndex] = Color.white;
                }
            }

            m_Mesh.Clear();
            m_Mesh.SetVertices(m_Positions);
            m_Mesh.SetUVs(0, uvs);
            m_Mesh.SetColors(colors);
            uvs.Dispose();
            colors.Dispose();

            // No particles have been placed yet, so the triangles are filled on the first render.
            m_TrianglesStale = true;
        }

        // Moves the sheet to the particles and draws it.
        public void Render(PhysicsWorld world)
        {
            // The positions of every particle are read in one call.
            // An erased particle's body is left out of the results rather than leaving a gap, so each result is matched to its particle in order.
            using var transforms = PhysicsBody.GetBatchTransform(m_Bodies.AsReadOnlySpan());
            if (transforms.Length == 0)
                return;

            var transformPlane = world.transformPlane;
            var bounds = new Bounds();
            var transformIndex = 0;

            for (var particleIndex = 0; particleIndex < m_Bodies.Length; ++particleIndex)
            {
                var remains = transformIndex < transforms.Length && transforms[transformIndex].physicsBody == m_Bodies[particleIndex];

                // A particle that has gone since the last frame takes its squares with it, so the triangles must be refilled.
                if (m_Remaining[particleIndex] != remains)
                {
                    m_Remaining[particleIndex] = remains;
                    m_TrianglesStale = true;
                }

                if (!remains)
                    continue;

                var position = PhysicsMath.ToPosition3D(transforms[transformIndex].position, Vector3.zero, transformPlane);
                m_Positions[particleIndex] = position;

                if (transformIndex++ == 0)
                    bounds = new Bounds(position, Vector3.zero);
                else
                    bounds.Encapsulate(position);
            }

            m_Mesh.SetVertices(m_Positions, 0, m_Positions.Length, MeshUpdateFlags.DontRecalculateBounds);

            if (m_TrianglesStale)
            {
                UpdateTriangles();
                m_TrianglesStale = false;
            }

            m_Mesh.bounds = bounds;
            Graphics.RenderMesh(m_RenderParams, m_Mesh, 0, Matrix4x4.identity);
        }

        // Fills the triangles of every square whose four corners all remain.
        private void UpdateTriangles()
        {
            var triangleIndexCount = 0;

            for (var row = 0; row < m_Rows - 1; ++row)
            {
                for (var column = 0; column < m_Columns - 1; ++column)
                {
                    var topLeft = row * m_Columns + column;
                    var topRight = topLeft + 1;
                    var bottomLeft = topLeft + m_Columns;
                    var bottomRight = bottomLeft + 1;

                    if (!m_Remaining[topLeft] || !m_Remaining[topRight] || !m_Remaining[bottomLeft] || !m_Remaining[bottomRight])
                        continue;

                    m_Triangles[triangleIndexCount++] = (ushort)topLeft;
                    m_Triangles[triangleIndexCount++] = (ushort)topRight;
                    m_Triangles[triangleIndexCount++] = (ushort)bottomRight;
                    m_Triangles[triangleIndexCount++] = (ushort)topLeft;
                    m_Triangles[triangleIndexCount++] = (ushort)bottomRight;
                    m_Triangles[triangleIndexCount++] = (ushort)bottomLeft;
                }
            }

            m_Mesh.SetIndices(m_Triangles, 0, triangleIndexCount, MeshTopology.Triangles, 0, calculateBounds: false);
        }

        // Releases the buffers sized for the current cloth.
        private void DisposeBuffers()
        {
            if (m_Bodies.IsCreated)
                m_Bodies.Dispose();

            if (m_Remaining.IsCreated)
                m_Remaining.Dispose();

            if (m_Positions.IsCreated)
                m_Positions.Dispose();

            if (m_Triangles.IsCreated)
                m_Triangles.Dispose();
        }

        // The sheet and how it is drawn.
        private readonly Mesh m_Mesh;
        private readonly RenderParams m_RenderParams;

        // The size of the current cloth, its particle bodies, which of them remain, their positions and the triangles of the squares that remain.
        private int m_Columns;
        private int m_Rows;
        private NativeArray<PhysicsBody> m_Bodies;
        private NativeArray<bool> m_Remaining;
        private NativeArray<Vector3> m_Positions;
        private NativeArray<ushort> m_Triangles;

        // Whether a particle has gone since the triangles were last filled.
        private bool m_TrianglesStale;
    }

    #endregion
}
