-- Put alternatives on layers such as "Variant Hat" and "Variant Crown".
-- Keep the trigger and shared artwork on Main.
function OnTrigger()
    local layers = Sketch.layers
    local variants = {}
    local hidden = {}
    for i = 0, layers.count - 1 do
        local layer = layers[i]
        if layer.name:match("^Variant ") then
            table.insert(variants, layer)
            if not layer.visible then table.insert(hidden, layer) end
        end
    end

    if #variants < 2 then
        print("Name at least two layers Variant A, Variant B, etc.")
        return
    end
    -- Pick a hidden alternative when possible so every click changes the result.
    local choices = #hidden > 0 and hidden or variants
    local choice = choices[math.random(#choices)]
    for _, variant in ipairs(variants) do
        if variant == choice then variant:Show() else variant:Hide() end
    end
end
