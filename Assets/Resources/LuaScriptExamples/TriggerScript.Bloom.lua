Settings = {
    description="Open layers like petals, then close them in reverse order."
}

-- Unfold visible layers like petals, then close them in reverse order.
-- Pick petals in sequence. Leave Layers empty to skip layers with triggers.
Parameters = {
    layers = { label = "Layers", type = "layer", allowMultiple = true },
    spread = { label = "Spread", type = "float", min = 0.1, max = 5, default = 1 },
    angle = { label = "Tilt", type = "int", min = -90, max = 90, default = 45 },
    spacing = { label = "Delay per petal", type = "float", min = 0, max = 1, default = 0.12 },
    hold = { label = "Hold open", type = "float", min = 0, max = 5, default = 1 },
    seconds = { label = "Seconds", type = "float", min = 0.1, max = 4, default = 0.8 }
}

local function unfold(layer, direction, delay, close)
    Timer:After(delay, function()
        if layer.moving or not layer.visible then return end
        local home, rotation = layer.center, layer.rotation
        local tilt = Rotation:AngleAxis(Parameters.angle, Vector3:Cross(Vector3.up, direction))
        layer:AnimateTo(home + direction * Parameters.spread, tilt * rotation, Parameters.seconds)
        Timer:After(close - delay, function()
            layer:AnimateTo(home, rotation, Parameters.seconds)
        end)
    end)
end

function OnTrigger()
    local auto = Parameters.layers.count == 0
    local layers = auto and Sketch.layers or Parameters.layers
    local parts, centre = {}, Vector3.zero
    for i = 0, layers.count - 1 do
        local layer = layers[i]
        if layer.visible and (not auto or not layer.hasTriggers) then
            -- Wait for the whole flower to return home, including the hold phase.
            if layer.moving or (layer.center - layer.startCenter).magnitude > 0.001 then return end
            table.insert(parts, layer)
            centre = centre + layer.center
        end
    end
    if #parts == 0 then return end
    centre = centre / #parts
    local last = (#parts - 1) * Parameters.spacing
    for i, layer in ipairs(parts) do
        local offset = layer.center - centre
        local radial = Vector3:New(offset.x, 0, offset.z)
        if radial.magnitude < 0.001 then
            local angle = 2 * math.pi * (i - 1) / #parts
            radial = Vector3:New(math.cos(angle), 0, math.sin(angle))
        end
        local delay = (i - 1) * Parameters.spacing
        unfold(layer, radial.normalized, delay, 2 * last + Parameters.seconds + Parameters.hold - delay)
    end
end
