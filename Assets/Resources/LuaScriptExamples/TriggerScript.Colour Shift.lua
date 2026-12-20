Settings = {
    description="Shift the hues of visible strokes on selected layers."
}

-- Rotate the palette without flattening the differences between stroke colours.
-- Leave Layers empty to shift all visible strokes. Try 120 degrees for a three-colour cycle.
Parameters = {
    layers = { label = "Layers", type = "layer", allowMultiple = true },
    degrees = { label = "Hue (degrees)", type = "int", min = -180, max = 180, default = 120 },
    alternate = { label = "Alternate direction", type = "toggle", default = false }
}

function OnTrigger()
    local layers = Parameters.layers.count > 0 and Parameters.layers or Sketch.layers
    local shift = Parameters.degrees / 360
    for i = 0, layers.count - 1 do
        local layer = layers[i]
        if layer.visible then
            local strokes = layer.strokes
            for j = 0, strokes.count - 1 do
                local stroke = strokes[j]
                local hsv = stroke.brushColor.hsv
                if hsv.y > 0 then
                    stroke.brushColor = Color:HsvToRgb((hsv.x + shift) % 1, hsv.y, hsv.z)
                end
            end
            if Parameters.alternate then shift = -shift end
        end
    end
end
