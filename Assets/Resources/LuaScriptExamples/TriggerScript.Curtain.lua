Settings = {
    description="Part two or more layers. Activate again to close them."
}

-- Choose two or more curtain layers. Touch again to close them.
-- The left and right halves part around their original horizontal midpoint.
Parameters = {
    layers = { label = "Layers", type = "layer", allowMultiple = true },
    distance = { label = "Open distance", type = "float", min = 0.1, max = 10, default = 2 },
    seconds = { label = "Seconds", type = "float", min = 0.1, max = 4, default = 0.8 }
}

function OnTrigger()
    local layers = Parameters.layers
    if layers.count < 2 then
        print("Choose at least two curtain layers.")
        return
    end
    local left, right = math.huge, -math.huge
    local open = false
    for i = 0, layers.count - 1 do
        local layer = layers[i]
        if layer.moving then return end
        local x = layer.startCenter.x
        left, right = math.min(left, x), math.max(right, x)
        if (layer.center - layer.startCenter).magnitude > 0.001 then open = true end
    end
    for i = 0, layers.count - 1 do
        local layer = layers[i]
        local target = layer.startCenter
        if not open then
            local x = target.x - (left + right) / 2
            local goLeft = x < 0 or (x == 0 and i % 2 == 0)
            target = target + Vector3.right * (goLeft and -Parameters.distance or Parameters.distance)
        end
        layer:AnimateTo(target, layer.rotation, Parameters.seconds)
    end
end
