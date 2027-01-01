Settings = {
    description="Trace the strokes with a few straight segments each."
}

-- Strip strokes back to a few straight bones. Set Offset to compare
-- the skeleton side by side with the painting. Reset clears the study.
Parameters = {
    layers = { label = "Layers", type = "layer", allowMultiple = true },
    bones = { label = "Bones per stroke", type = "int", min = 1, max = 20, default = 5 },
    offset = { label = "Offset", type = "float", min = -10, max = 10, default = 0 },
    ink = { label = "Ink", type = "color", default = Color:New(0.9, 0.76, 0.56) },
    width = { label = "Line width", type = "float", min = 0.01, max = 0.5, default = 0.06 }
}

function OnTrigger()
    local layers = Parameters.layers.count > 0 and Parameters.layers or Sketch.layers
    for i = 0, layers.count - 1 do
        local layer = layers[i]
        if layer.visible then
            local strokes = layer.strokes
            for j = 0, strokes.count - 1 do
                local stroke = strokes[j]
                if stroke.count > 1 then
                    local bones = math.min(Parameters.bones, stroke.count - 1)
                    local path = Path:New()
                    for k = 0, bones do
                        local index = math.floor(k * (stroke.count - 1) / bones)
                        local p = stroke[index].position + Vector3.right * Parameters.offset
                        path:Insert(Transform:New(p))
                    end
                    path:SubdivideSegments(4)
                    path:DrawPreview("Ink", Parameters.width, Parameters.ink, layer)
                    if Parameters.offset == 0 then stroke:Hide() end
                end
            end
        end
    end
end
