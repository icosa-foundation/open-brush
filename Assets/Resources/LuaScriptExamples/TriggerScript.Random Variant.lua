-- Show one randomly chosen layer, avoiding the previous choice.
-- Layers with triggers stay untouched so the controls remain available.
function OnTrigger()
    local layers = Sketch.layers
    local variants = {}
    local hidden = {}
    for i = 0, layers.count - 1 do
        local layer = layers[i]
        if not layer.hasTriggers then
            table.insert(variants, layer)
            if not layer.visible then table.insert(hidden, layer) end
        end
    end

    if #variants < 2 then
        print("Add at least two layers without triggers to switch variants.")
        return
    end
    -- Pick a hidden alternative when possible so every click changes the result.
    local choices = #hidden > 0 and hidden or variants
    local choice = choices[math.random(#choices)]
    for _, variant in ipairs(variants) do
        if variant == choice then variant:Show() else variant:Hide() end
    end
end
