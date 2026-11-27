// Regla de cantidades de material (misma lista que Helpers/QuantityRules.cs).
// Las unidades de conteo (Pieza, Juego, Paquete, Rollo…) avanzan de a 1 con las flechas del input;
// las unidades de medida (Metro, Kg, Litro…) admiten decimales con step="any" (las flechas avanzan de a 1).
// Uso:
//   QtyStep.forUnit(unit)  → "1" | "any"
//   QtyStep.isWhole(unit)  → true si es unidad de conteo conocida
//   QtyStep.apply(input, unit) → pone step e inputmode (y corrige min con decimales si step="1")
//   QtyStep.bind(root)     → aplica a inputs estáticos data-unit="…" y a los vinculados data-unit-from="<selector>"
// Si la unidad no se conoce en el cliente, usar "any": las flechas avanzan de a 1 y el servidor valida.
(function () {
    'use strict';

    var MEASURE_UNITS = ['METRO', 'METROS', 'M', 'MT', 'MTS', 'CM',
        'KG', 'KGS', 'KILO', 'KILOS', 'KILOGRAMO', 'KILOGRAMOS', 'G', 'GR', 'GRS', 'GRAMO', 'GRAMOS',
        'L', 'LT', 'LTS', 'LITRO', 'LITROS', 'ML', 'MILILITRO', 'MILILITROS', 'CC',
        'OZ', 'ONZA', 'ONZAS', 'LB', 'LIBRA', 'LIBRAS'];

    function normalize(unit) {
        var value = String(unit == null ? '' : unit);
        if (!value) return '';
        return value
            .normalize('NFD').replace(/[\u0300-\u036f]/g, '')
            .replace(/[\s.]/g, '')
            .toUpperCase();
    }

    // En el cliente una unidad desconocida NO se trata como entera: se usa "any" y el servidor aplica la regla completa.
    function isWhole(unit) {
        var normalized = normalize(unit);
        return normalized !== '' && MEASURE_UNITS.indexOf(normalized) === -1;
    }

    function forUnit(unit) { return isWhole(unit) ? '1' : 'any'; }

    function apply(input, unit) {
        if (!input) return;
        var whole = isWhole(unit);
        input.setAttribute('step', whole ? '1' : 'any');
        input.setAttribute('inputmode', whole ? 'numeric' : 'decimal');
        // field-feedback.js muestra el aviso en vivo («Escribe un número entero: «Pieza» se cuenta de a 1»).
        if (!input.hasAttribute('data-ff') || input.getAttribute('data-ff') === 'qty') {
            input.setAttribute('data-ff', 'qty');
            input.setAttribute('data-ff-unit', unit == null ? '' : String(unit));
        }
        // Nunca dejar min="0.01" junto con step="1": el navegador toma min como base y los enteros quedan inválidos.
        if (whole) {
            var min = parseFloat(input.getAttribute('min'));
            if (isFinite(min) && min > 0 && min % 1 !== 0) input.setAttribute('min', '1');
        }
    }

    // Input con data-unit-from="<selector>": la unidad vive en otro control de la misma fila
    // (p. ej. la columna editable «Unidad» de los ítems de una salida L-3).
    function applyFromSource(input) {
        var selector = input.getAttribute('data-unit-from');
        if (!selector) return;
        var row = input.closest('tr') || document;
        var source = row.querySelector(selector);
        apply(input, source ? source.value : null);
    }

    function bind(root) {
        var scope = root || document;
        Array.prototype.forEach.call(scope.querySelectorAll('[data-unit]'), function (input) {
            apply(input, input.getAttribute('data-unit'));
        });
        Array.prototype.forEach.call(scope.querySelectorAll('[data-unit-from]'), function (input) {
            if (input.__qtyStepBound) return;
            input.__qtyStepBound = true;
            applyFromSource(input);
            var selector = input.getAttribute('data-unit-from');
            if (!selector) return;
            var row = input.closest('tr') || document;
            var source = row.querySelector(selector);
            if (!source || source.__qtyStepBound) return;
            source.__qtyStepBound = true;
            var onChange = function () { applyFromSource(input); };
            source.addEventListener('input', onChange);
            source.addEventListener('change', onChange);
        });
    }

    document.addEventListener('DOMContentLoaded', function () { bind(document); });
    if (document.readyState !== 'loading') bind(document);

    // Filas agregadas por JavaScript (plantillas de ítems, buscadores): se vinculan al insertarse.
    if (typeof MutationObserver === 'function' && document.body) {
        new MutationObserver(function (mutations) {
            for (var i = 0; i < mutations.length; i++) {
                Array.prototype.forEach.call(mutations[i].addedNodes, function (node) {
                    if (node.nodeType !== 1) return;
                    if (node.matches && node.matches('[data-unit]')) apply(node, node.getAttribute('data-unit'));
                    if (node.matches && node.matches('[data-unit-from]')) applyFromSource(node);
                    if (node.querySelectorAll) bind(node);
                });
            }
        }).observe(document.body, { childList: true, subtree: true });
    }

    window.QtyStep = { normalize: normalize, isWhole: isWhole, forUnit: forUnit, apply: apply, bind: bind };
})();
