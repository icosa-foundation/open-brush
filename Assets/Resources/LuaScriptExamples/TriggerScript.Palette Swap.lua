Settings = {
    description="Tint shadows and highlights with two chosen colours."
}

-- Reinterpret the painting as a two-ink print. Match both colours for
-- monochrome, or choose contrasting hues for shadows and highlights.
-- Each stroke keeps its brightness, even across successive palette changes.
Parameters = {
    layers = { label = "Layers", type = "layer", allowMultiple = true },
    shadows = { label = "Shadows", type = "color", default = Color:New(0.20, 0.12, 0.68) },
    lights = { label = "Highlights", type = "color", default = Color:New(1, 0.62, 0.14) }
}

function OnTrigger()
    local layers = Parameters.layers.count > 0 and Parameters.layers or Sketch.layers
    for i = 0, layers.count - 1 do
        local layer = layers[i]
        if layer.visible then
            local strokes = layer.strokes
            for j = 0, strokes.count - 1 do
                local stroke = strokes[j]
                local value = stroke.brushColor.hsv.z
                local ink = Color:Lerp(Parameters.shadows, Parameters.lights, value).hsv
                stroke.brushColor = Color:HsvToRgb(ink.x, ink.y, value)
            end
        end
    end
end
