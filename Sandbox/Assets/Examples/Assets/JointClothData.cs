using UnityEngine;

/// <summary>
/// Holds the assets the Cloth example draws its textured sheet with.
/// </summary>
[CreateAssetMenu(fileName = "JointClothData", menuName = "2D Physics/Example Data/Cloth")]
public sealed class JointClothData : ExampleSceneData
{
    /// <summary>
    /// The material the sheet is drawn with, whose texture is stretched once across the whole cloth.
    /// </summary>
    /// <remarks>
    /// A folded cloth shows the back of some of its triangles, so the material's shader must draw both sides.
    /// </remarks>
    public Material clothMaterial;
}
