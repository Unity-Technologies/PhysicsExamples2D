using UnityEngine;

/// <summary>
/// Adds the cloth's controls to the Workshop: a Release button that drops the pins, the layout controls, which rebuild the cloth, and the spring, wind, rendering and tearing controls, which act on it live.
/// </summary>
public sealed class ClothOptions : WorkshopOptionsProvider
{
    /// <summary>
    /// Adds the Release button and the cloth's controls to the menu.
    /// </summary>
    protected override void SetupOptions()
    {
        if (m_Contents == null)
            return;

        m_ReleaseButton = controlsMenu[0];
        m_ReleaseButton.Set("Release");
        m_ReleaseButton.button.clickable.clicked += m_Contents.ReleasePins;

        // Layout.
        AddEnum("Pin Mode", m_Contents.pinMode, value =>
        {
            m_Contents.pinMode = value;
            m_Contents.Rebuild();
        });

        AddSliderInt("Columns", m_Contents.columns, 4, 40, value =>
        {
            m_Contents.columns = value;
            m_Contents.Rebuild();
        });

        AddSliderInt("Rows", m_Contents.rows, 4, 25, value =>
        {
            m_Contents.rows = value;
            m_Contents.Rebuild();
        });

        // Springs.
        AddSlider("Stretch Stiffness", m_Contents.stretchStiffness, 1f, 60f, value => m_Contents.stretchStiffness = value);
        AddSlider("Shear Stiffness", m_Contents.shearStiffness, 0f, 60f, value => m_Contents.shearStiffness = value);
        AddSlider("Damping", m_Contents.damping, 0f, 2f, value => m_Contents.damping = value);
        AddSlider("Max Stretch", m_Contents.maxStretch, 1f, 2f, value => m_Contents.maxStretch = value);

        // Wind.
        AddSlider("Wind Speed", m_Contents.windSpeed, 0f, ClothContents.MaxWindSpeed, value => m_Contents.windSpeed = value);
        AddSlider("Gust", m_Contents.gust, 0f, ClothContents.MaxGust, value => m_Contents.gust = value);

        // Rendering.
        AddToggle("Render", m_Contents.rendering, value => m_Contents.rendering = value);

        // Tearing.
        AddToggle("Tearing", m_Contents.tearing, value => m_Contents.tearing = value);
    }

    // The controls menu outlives this example, so the button's click is handed back when the example unloads.
    private void OnDisable()
    {
        if (m_ReleaseButton != null && m_Contents != null)
            m_ReleaseButton.button.clickable.clicked -= m_Contents.ReleasePins;

        m_ReleaseButton = null;
    }

    #region Internal

    [SerializeField]
    private ClothContents m_Contents;

    private ControlsMenu.CustomButton m_ReleaseButton;

    #endregion
}
