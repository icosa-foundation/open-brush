Settings = {
    description="Turn alternate layers in opposite directions."
}

-- Stack translucent patterns on separate layers. Each touch turns adjacent
-- layers in opposite directions around their shared centre in the drawing plane.
Parameters = {
    layers = { label = "Layers", type = "layer", allowMultiple = true },
    degrees = { label = "Turn angle", type = "int", min = -180, max = 180, default = 30 },
    horizontal = { label = "Flat on floor", type = "toggle", default = false },
    seconds = { label = "Seconds", type = "float", min = 0.1, max = 4, default = 0.8 }
}

function OnTrigger()
    local auto = Parameters.layers.count == 0
    local layers = auto and Sketch.layers or Parameters.layers
    local parts, centre = {}, Vector3.zero
    for i = 0, layers.count - 1 do
        local layer = layers[i]
        if layer.visible and (not auto or not layer.hasTriggers) then
            if layer.moving then return end
            table.insert(parts, layer)
            centre = centre + layer.startCenter
        end
    end
    if #parts == 0 then return end
    centre = centre / #parts
    local axis = Parameters.horizontal and Vector3.up or Vector3.forward
    local angle = Parameters.degrees
    for _, layer in ipairs(parts) do
        layer:RotateAround(centre, Rotation:AngleAxis(angle, axis), Parameters.seconds)
        angle = -angle
    end
end
