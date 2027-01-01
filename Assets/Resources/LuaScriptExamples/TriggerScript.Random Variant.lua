Settings = {
    description="Show a random layer from a set of alternatives."
}

-- Show one randomly chosen layer, avoiding the previous choice.
-- Choose the variants in Parameters. With none selected, use all layers without triggers.
Parameters = {
    variants = { label = "Variants", type = "layer", allowMultiple = true }
}

function OnTrigger()
    local automatic = Parameters.variants.count == 0
    local layers = automatic and Sketch.layers or Parameters.variants
    local variants = {}
    local hidden = {}
    for i = 0, layers.count - 1 do
        local layer = layers[i]
        if not automatic or not layer.hasTriggers then
            table.insert(variants, layer)
            if not layer.visible then table.insert(hidden, layer) end
        end
    end

    if #variants < 2 then
        print("Choose at least two variants or leave the selection empty to use layers without triggers.")
        return
    end
    -- Pick a hidden alternative when possible so every click changes the result.
    local choices = #hidden > 0 and hidden or variants
    local choice = choices[math.random(#choices)]
    for _, variant in ipairs(variants) do
        if variant == choice then variant:Show() else variant:Hide() end
    end
end
