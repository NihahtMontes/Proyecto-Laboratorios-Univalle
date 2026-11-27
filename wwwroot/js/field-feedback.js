// Validación con ayuda en vivo (27/11/2026). Lo usan los inputs con data-ff que prepara
// TagHelpers/FieldFeedbackTagHelper (atributo ff-kind en <input asp-for>):
// - arriba del campo, el ejemplo y el formato (o la lista de requisitos de la contraseña);
// - en verde «Correcto» apenas el valor es válido, mientras se escribe;
// - en rojo cómo corregirlo al salir del campo o al enviar; desde ahí el error se actualiza en vivo.
// Las reglas son las del servidor: los data-val-* de los atributos del InputModel, evaluados por
// jQuery Validate cuando el formulario lo tiene. Sin validador se usa la validación nativa del navegador.
// También maneja el botón del ojo de las contraseñas (data-ff-toggle): su estado sale siempre de input.type.
(function () {
    'use strict';

    var LIVE_DELAY = 500;
    var states = typeof WeakMap === 'function' ? new WeakMap() : null;
    var liveRegion = null;
    var liveTimer = null;

    // ---------- utilidades ----------

    function jq() { return window.jQuery; }

    function each(list, fn) { Array.prototype.forEach.call(list || [], fn); }

    function cssEscape(value) {
        var text = String(value == null ? '' : value);
        return window.CSS && typeof window.CSS.escape === 'function' ? window.CSS.escape(text) : text.replace(/["\\]/g, '\\$&');
    }

    function stateOf(input) {
        if (!states) { input.__ffState = input.__ffState || { dirty: false, touched: false }; return input.__ffState; }
        var state = states.get(input);
        if (!state) { state = { dirty: false, touched: false }; states.set(input, state); }
        return state;
    }

    function ensureId(input) {
        if (!input.id) input.id = 'ff-' + Math.random().toString(36).slice(2, 10);
        return input.id;
    }

    function describedBy(input, id, add) {
        var ids = (input.getAttribute('aria-describedby') || '').split(/\s+/).filter(function (x) { return x && x !== id; });
        if (add) ids.push(id);
        if (ids.length) input.setAttribute('aria-describedby', ids.join(' '));
        else input.removeAttribute('aria-describedby');
    }

    function anchorOf(input) {
        return input.closest('.input-group, .input-group-custom') || input;
    }

    function insertAfter(reference, node) {
        reference.parentNode.insertBefore(node, reference.nextSibling);
    }

    function kindOf(input) { return input.getAttribute('data-ff') || ''; }

    function isCompact(input) { return !!input.closest('td'); }

    function labelText(input) {
        var label = input.labels && input.labels[0];
        return label ? label.textContent.replace(/\*/g, '').replace(/\s+/g, ' ').trim() : '';
    }

    // Span de jQuery Validate unobtrusive (asp-validation-for) del campo, si la vista lo tiene.
    function validationSpan(input) {
        if (!input.name) return null;
        var scope = input.form || document;
        return scope.querySelector('[data-valmsg-for="' + cssEscape(input.name) + '"]');
    }

    function validatorOf(input) {
        var $ = jq();
        if (!$ || !$.validator || !input.form) return null;
        return $(input.form).data('validator') || null;
    }

    // ---------- política de contraseña (replica PasswordValidator de ASP.NET Core Identity) ----------

    function readPolicy(input) {
        var d = input.dataset;
        if (!d || !d.ffPwMin) return null;
        return {
            min: parseInt(d.ffPwMin, 10) || 0,
            unique: parseInt(d.ffPwUnique, 10) || 0,
            upper: d.ffPwUpper === 'true',
            lower: d.ffPwLower === 'true',
            digit: d.ffPwDigit === 'true',
            symbol: d.ffPwSymbol === 'true'
        };
    }

    // Identity cuenta unidades UTF-16 (password.Length, Distinct()) y solo A-Z, a-z y 0-9 ASCII:
    // cualquier otro carácter (ñ, tildes, espacio) cuenta como símbolo.
    function policyStatus(value, policy) {
        var text = String(value == null ? '' : value);
        var list = [];
        if (!policy) return list;
        if (policy.min > 0) list.push({ rule: 'min', ok: text.length >= policy.min, n: policy.min });
        if (policy.upper) list.push({ rule: 'upper', ok: /[A-Z]/.test(text) });
        if (policy.lower) list.push({ rule: 'lower', ok: /[a-z]/.test(text) });
        if (policy.digit) list.push({ rule: 'digit', ok: /[0-9]/.test(text) });
        if (policy.symbol) list.push({ rule: 'symbol', ok: /[^A-Za-z0-9]/.test(text) });
        if (policy.unique > 0) {
            var distinct = {};
            for (var i = 0; i < text.length; i++) distinct[text.charAt(i)] = true;
            list.push({ rule: 'unique', ok: Object.keys(distinct).length >= policy.unique, n: policy.unique });
        }
        return list;
    }

    var REQUIREMENT = {
        min: function (n) { return n + ' caracteres o más'; },
        upper: function () { return 'Mayúscula (A-Z)'; },
        lower: function () { return 'Minúscula (a-z)'; },
        digit: function () { return 'Número (0-9)'; },
        symbol: function () { return 'Símbolo (! # $ %…)'; },
        unique: function (n) { return n + ' caracteres distintos'; }
    };

    var MISSING = {
        min: function (n) { return 'al menos ' + n + ' caracteres'; },
        upper: function () { return 'una mayúscula'; },
        lower: function () { return 'una minúscula'; },
        digit: function () { return 'un número'; },
        symbol: function () { return 'un símbolo'; },
        unique: function (n) { return n + ' caracteres distintos'; }
    };

    function missingMessage(value, policy) {
        var missing = policyStatus(value, policy).filter(function (r) { return !r.ok; })
            .map(function (r) { return MISSING[r.rule](r.n); });
        if (!missing.length) return '';
        var last = missing.pop();
        return 'Te falta: ' + (missing.length ? missing.join(', ') + ' y ' + last : last) + '.';
    }

    function updateRequirements(input) {
        var list = document.getElementById(input.id + '-ffreqs');
        if (!list) return;
        policyStatus(input.value, readPolicy(input)).forEach(function (r) {
            var item = list.querySelector('[data-rule="' + r.rule + '"]');
            if (!item) return;
            item.classList.toggle('ff-met', r.ok);
            var icon = item.querySelector('i');
            if (icon) icon.className = r.ok ? 'fas fa-check-circle' : 'far fa-circle';
            var state = item.querySelector('.ff-req-state');
            if (state) state.textContent = r.ok ? ' (cumplido)' : ' (pendiente)';
        });
    }

    // ---------- reglas propias en jQuery Validate (independientes del orden de carga) ----------

    // Correo con el dominio exigido (Registro: StudentAccess.InstitutionalDomain).
    function domainMessage(input) {
        var domain = input.getAttribute('data-ff-domain');
        var value = String(input.value || '').trim();
        if (!domain || !value) return '';
        var at = value.lastIndexOf('@');
        if (at > 0 && value.slice(at + 1).toLowerCase() === domain.toLowerCase()) return '';
        return 'Usa tu correo institucional de estudiante (@' + domain + ').';
    }

    // Fecha que no puede ser anterior a otra (data-ff-after = id del otro campo), con el mensaje del servidor.
    function afterMessage(input) {
        var otherId = input.getAttribute('data-ff-after');
        var other = otherId ? document.getElementById(otherId) : null;
        if (!other || !input.value || !other.value || input.value >= other.value) return '';
        return input.getAttribute('data-ff-after-msg') || 'La fecha no puede ser anterior a la de inicio.';
    }

    function registerValidatorRules() {
        var $ = jq();
        if (!$ || !$.validator) return;
        if (!$.validator.methods.ffpassword) {
            $.validator.addMethod('ffpassword', function (value, element) {
                if (this.optional(element)) return true;
                return missingMessage(value, readPolicy(element)) === '';
            }, function (params, element) {
                return missingMessage(element.value, readPolicy(element)) || 'Revisa la contraseña.';
            });
            $.validator.addMethod('ffdomain', function (value, element) {
                return this.optional(element) || domainMessage(element) === '';
            }, function (params, element) { return domainMessage(element); });
            $.validator.addMethod('ffafter', function (value, element) {
                return this.optional(element) || afterMessage(element) === '';
            }, function (params, element) { return afterMessage(element); });
        }
        each(document.querySelectorAll('input[data-ff="password-new"], input[data-ff-domain], input[data-ff-after]'), function (input) {
            if (input.__ffRules || !validatorOf(input)) return;
            input.__ffRules = true;
            var rules = {};
            if (kindOf(input) === 'password-new') rules.ffpassword = true;
            if (input.hasAttribute('data-ff-domain')) rules.ffdomain = true;
            if (input.hasAttribute('data-ff-after')) rules.ffafter = true;
            $(input).rules('add', rules);
        });
    }

    function needsRules(input) {
        return !input.__ffRules && (kindOf(input) === 'password-new' || input.hasAttribute('data-ff-domain') || input.hasAttribute('data-ff-after'));
    }

    // ---------- motor de validación ----------

    // true = válido, false = inválido, null = sin decidir (por ejemplo, una regla remota pendiente).
    function silentCheck(input, validator) {
        var $ = jq();
        var rules = null;
        try { rules = $(input).rules(); } catch (e) { rules = null; }
        if (!rules) return nativeMessage(input) === '';
        var value = typeof validator.elementValue === 'function' ? validator.elementValue(input) : $(input).val();
        for (var method in rules) {
            if (!Object.prototype.hasOwnProperty.call(rules, method) || method === 'messages' || method === 'remote') continue;
            var fn = $.validator.methods[method];
            if (typeof fn !== 'function') continue;
            var result;
            try { result = fn.call(validator, value, input, rules[method]); } catch (e) { return null; }
            if (result === 'pending') return null;
            if (result === false) return false;
        }
        return true;
    }

    // AAAA-MM-DD (valor de input date) → DD/MM/AAAA.
    function dateText(iso) {
        var m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(String(iso || ''));
        return m ? m[3] + '/' + m[2] + '/' + m[1] : String(iso || '');
    }

    // Cantidades (qty-step.js): la unidad de conteo explica por qué va de a 1.
    function stepMessage(input) {
        var custom = input.getAttribute('data-ff-msg-step');
        if (custom) return custom;
        var unit = String(input.getAttribute('data-ff-unit') || '').trim();
        return unit ? 'Escribe un número entero: «' + unit + '» se cuenta de a 1.' : 'Escribe un número entero.';
    }

    // Mensaje en español cuando no hay jQuery Validate: '' si el valor es válido.
    function nativeMessage(input) {
        var d = input.dataset || {};
        var kind = kindOf(input);
        if (kind === 'password-new' && input.value) {
            var missing = missingMessage(input.value, readPolicy(input));
            if (missing) return missing;
        }
        if (d.ffMatch && input.value) {
            var other = document.getElementById(d.ffMatch);
            if (other && other.value !== input.value) return d.valEqualto || 'Las contraseñas no coinciden.';
        }
        var own = domainMessage(input) || afterMessage(input);
        if (own) return own;
        var v = input.validity;
        if (!v || v.valid) return '';
        if (v.valueMissing) return d.valRequired || 'Este campo es obligatorio.';
        if (v.badInput) return input.type === 'date' ? 'Elige una fecha válida.' : 'Escribe un número válido.';
        if (v.stepMismatch) return stepMessage(input);
        if (v.rangeUnderflow) return d.ffMsgMin || d.valRange || (input.type === 'date'
            ? 'Elige el ' + dateText(input.min) + ' o una fecha posterior.'
            : 'Escribe un valor mayor o igual a ' + input.min + '.');
        if (v.rangeOverflow) return d.ffMsgMax || d.valRange || (input.type === 'date'
            ? 'Elige el ' + dateText(input.max) + ' o una fecha anterior.'
            : 'Escribe un valor menor o igual a ' + input.max + '.');
        if (v.typeMismatch) return input.type === 'email' ? 'Escribe un correo válido, por ejemplo nombre@dominio.' : 'Revisa el formato.';
        if (v.patternMismatch) return d.valRegex || input.title || 'Revisa el formato.';
        if (v.tooShort) return d.valLength || ('Escribe al menos ' + input.minLength + ' caracteres.');
        return input.validationMessage || 'Revisa este campo.';
    }

    function nativeErrorElement(input, create) {
        var span = validationSpan(input);
        if (span) return span;
        var id = input.id + '-fferr';
        var element = document.getElementById(id);
        if (!element && create) {
            element = document.createElement('small');
            element.id = id;
            element.className = 'ff-err text-danger';
            insertAfter(anchorOf(input), element);
        }
        return element;
    }

    function showNativeError(input, message) {
        var element = nativeErrorElement(input, !!message);
        input.classList.toggle('input-validation-error', !!message);
        input.setAttribute('aria-invalid', message ? 'true' : 'false');
        if (!element) return;
        if (!element.id) element.id = input.id + '-fferr';
        element.textContent = message || '';
        if (element.hasAttribute('data-valmsg-for')) {
            element.classList.toggle('field-validation-error', !!message);
            element.classList.toggle('field-validation-valid', !message);
        }
        describedBy(input, element.id, !!message);
    }

    function errorText(input) {
        var element = validationSpan(input) || document.getElementById(input.id + '-fferr');
        return element ? element.textContent.replace(/\s+/g, ' ').trim() : '';
    }

    function setOk(input, show) {
        var ok = document.getElementById(input.id + '-ffok');
        input.classList.toggle('ff-valid', !!show);
        if (!ok) return;
        ok.hidden = !show;
        describedBy(input, ok.id, !!show);
    }

    function announceError(input) {
        var text = errorText(input);
        if (!text || !document.body) return;
        if (!liveRegion) {
            liveRegion = document.createElement('div');
            liveRegion.id = 'ff-live';
            liveRegion.className = 'sr-only';
            liveRegion.setAttribute('aria-live', 'polite');
            document.body.appendChild(liveRegion);
        }
        var label = labelText(input);
        clearTimeout(liveTimer);
        liveRegion.textContent = '';
        liveTimer = setTimeout(function () { liveRegion.textContent = (label ? label + ': ' : '') + text; }, LIVE_DELAY);
    }

    // Verde apenas es válido; rojo solo si el campo ya fue «tocado» (salió del campo o se intentó enviar).
    function update(input, announce) {
        if (!input || !input.isConnected) return;
        if (!input.__ff) enhanceOne(input); // p. ej. cantidades marcadas por qty-step.js después de insertarse
        var state = stateOf(input);
        var empty = input.value === '';
        var kind = kindOf(input);
        if (kind === 'password-new') updateRequirements(input);
        if (needsRules(input)) registerValidatorRules();
        if (kind === 'password-current') return;
        // Las cantidades usan siempre la validación nativa: qty-step.js decide step y min por unidad.
        var validator = kind === 'qty' ? null : validatorOf(input);
        if (validator) {
            if (state.touched) {
                var valid = validator.element(input) !== false;
                setOk(input, valid && !empty);
                if (!valid && announce) announceError(input);
                return;
            }
            var silent = silentCheck(input, validator);
            if (silent === true && !empty) {
                if (input.classList.contains('input-validation-error')) validator.element(input);
                setOk(input, true);
            } else {
                setOk(input, false);
            }
            return;
        }
        var message = nativeMessage(input);
        if (state.touched) {
            showNativeError(input, message);
            setOk(input, !message && !empty);
            if (message && announce) announceError(input);
        } else if (!message && !empty) {
            showNativeError(input, '');
            setOk(input, true);
        } else {
            setOk(input, false);
        }
    }

    // ---------- mejora del DOM ----------

    function buildHint(input) {
        var example = input.getAttribute('data-ff-example');
        var format = input.getAttribute('data-ff-format');
        if (!example && !format) return null;
        var hint = document.createElement('small');
        hint.id = input.id + '-ffhint';
        hint.className = 'ff-hint';
        hint.textContent = (example ? 'Ejemplo: ' + example : '') + (example && format ? ' · ' : '') + (format ? 'Formato: ' + format : '');
        return hint;
    }

    function buildRequirements(input) {
        var policy = readPolicy(input);
        if (!policy) return null;
        var list = document.createElement('ul');
        list.id = input.id + '-ffreqs';
        list.className = 'ff-reqs';
        policyStatus('', policy).forEach(function (r) {
            var item = document.createElement('li');
            item.setAttribute('data-rule', r.rule);
            var icon = document.createElement('i');
            icon.className = 'far fa-circle';
            icon.setAttribute('aria-hidden', 'true');
            var text = document.createElement('span');
            text.textContent = REQUIREMENT[r.rule](r.n);
            var state = document.createElement('span');
            state.className = 'ff-req-state sr-only';
            state.textContent = ' (pendiente)';
            item.appendChild(icon);
            item.appendChild(text);
            item.appendChild(state);
            list.appendChild(item);
        });
        return list;
    }

    function buildOk(input) {
        var ok = document.createElement('small');
        ok.id = input.id + '-ffok';
        ok.className = 'ff-ok' + (isCompact(input) ? ' ff-ok-compact' : '');
        ok.hidden = true;
        var icon = document.createElement('i');
        icon.className = 'fas fa-check-circle';
        icon.setAttribute('aria-hidden', 'true');
        ok.appendChild(icon);
        var text = kindOf(input) === 'password-confirm' ? 'Las contraseñas coinciden' : 'Correcto';
        var label = document.createElement('span');
        if (isCompact(input)) label.className = 'sr-only';
        label.textContent = ' ' + text;
        ok.appendChild(label);
        return ok;
    }

    function enhanceOne(input) {
        if (input.__ff) return;
        input.__ff = true;
        ensureId(input);
        var kind = kindOf(input);
        var anchor = anchorOf(input);

        if (kind !== 'password-current' && kind !== 'password-confirm') {
            var above = kind === 'password-new' ? buildRequirements(input) : buildHint(input);
            if (above) {
                anchor.parentNode.insertBefore(above, anchor);
                describedBy(input, above.id, true);
            }
        }
        if (kind !== 'password-current') {
            var span = validationSpan(input);
            var ok = buildOk(input);
            insertAfter(span && span.parentNode === anchor.parentNode ? span : anchor, ok);
        }
        if (!input.hasAttribute('aria-invalid')) input.setAttribute('aria-invalid', 'false');
        // Un error que vino del servidor se actualiza en vivo desde el primer cambio.
        if (input.classList.contains('input-validation-error')) stateOf(input).touched = true;
        if (input.classList.contains('ff-password-input')) {
            observeType(input);
            syncToggle(input);
        }
        if (kind === 'password-new') updateRequirements(input);
    }

    function enhance(root) {
        var scope = root || document;
        if (scope.nodeType === 1 && scope.matches('[data-ff]')) enhanceOne(scope);
        if (scope.querySelectorAll) each(scope.querySelectorAll('[data-ff]'), enhanceOne);
    }

    // ---------- ojo de la contraseña ----------

    function syncToggle(input) {
        if (!input || !input.id) return;
        var visible = input.type === 'text';
        each(document.querySelectorAll('[data-ff-toggle="' + cssEscape(input.id) + '"]'), function (button) {
            button.setAttribute('aria-pressed', visible ? 'true' : 'false');
            button.setAttribute('title', visible ? 'Ocultar contraseña' : 'Mostrar contraseña');
            var icon = button.querySelector('i');
            if (icon) {
                icon.classList.toggle('fa-eye', !visible);
                icon.classList.toggle('fa-eye-slash', visible);
            }
        });
    }

    var typeObserver = typeof MutationObserver === 'function'
        ? new MutationObserver(function (mutations) { mutations.forEach(function (m) { syncToggle(m.target); }); })
        : null;

    function observeType(input) {
        if (typeObserver) typeObserver.observe(input, { attributes: true, attributeFilter: ['type'] });
    }

    function setPasswordVisible(input, visible) {
        if (!input) return;
        var focused = document.activeElement === input;
        var start = null;
        var end = null;
        if (focused) { try { start = input.selectionStart; end = input.selectionEnd; } catch (e) { start = null; } }
        input.type = visible ? 'text' : 'password';
        syncToggle(input);
        if (focused && start !== null) { try { input.setSelectionRange(start, end); } catch (e) { /* sin selección */ } }
    }

    function hidePasswords(scope) {
        each((scope || document).querySelectorAll('.ff-password-input'), function (input) {
            if (input.type !== 'password') setPasswordVisible(input, false);
        });
    }

    // ---------- eventos (delegados: también sirven para campos agregados después) ----------

    function fieldFrom(event) {
        var target = event.target;
        return target && target.nodeType === 1 && target.hasAttribute('data-ff') ? target : null;
    }

    // Campos que dependen de este: la confirmación de la contraseña y la fecha que no puede ser anterior.
    function dependents(input) {
        if (!input.id) return [];
        var id = cssEscape(input.id);
        return Array.prototype.slice.call(document.querySelectorAll('[data-ff-match="' + id + '"], [data-ff-after="' + id + '"]'));
    }

    document.addEventListener('input', function (event) {
        var input = fieldFrom(event);
        if (!input) return;
        stateOf(input).dirty = true;
        update(input, false);
        dependents(input).forEach(function (other) { if (other.value) update(other, false); });
    });

    document.addEventListener('change', function (event) {
        var input = fieldFrom(event);
        if (!input || input.type === 'text' || input.type === 'password' || input.type === 'email' || input.type === 'tel') return;
        var state = stateOf(input);
        state.dirty = true;
        state.touched = true;
        update(input, true);
        dependents(input).forEach(function (other) { if (other.value) update(other, false); });
    });

    document.addEventListener('focusout', function (event) {
        var input = fieldFrom(event);
        if (!input) return;
        var state = stateOf(input);
        if (!state.dirty && !state.touched) return;
        state.touched = true;
        update(input, true);
    });

    document.addEventListener('click', function (event) {
        var button = event.target && event.target.closest ? event.target.closest('[data-ff-toggle]') : null;
        if (!button) return;
        event.preventDefault();
        var input = document.getElementById(button.getAttribute('data-ff-toggle'));
        if (input) setPasswordVisible(input, input.type === 'password');
    });

    // Al intentar enviar, todos los campos cuentan como tocados (jQuery Validate ya enfoca el primero con error).
    document.addEventListener('submit', function (event) {
        var form = event.target;
        if (!form || !form.querySelectorAll) return;
        var fields = form.querySelectorAll('[data-ff]');
        each(fields, function (input) { stateOf(input).touched = true; });
        setTimeout(function () { each(fields, function (input) { update(input, false); }); }, 0);
    }, true);

    // Si el envío sigue (nadie lo canceló), la contraseña vuelve a ocultarse antes de salir de la página.
    document.addEventListener('submit', function (event) {
        if (!event.defaultPrevented) hidePasswords(event.target);
    });
    window.addEventListener('pagehide', function () { hidePasswords(document); });

    // El navegador marca los campos inválidos al enviar un formulario sin jQuery Validate.
    document.addEventListener('invalid', function (event) {
        var input = fieldFrom(event);
        if (!input) return;
        stateOf(input).touched = true;
        update(input, false);
    }, true);

    // ---------- arranque ----------

    function start() {
        enhance(document);
        if (typeof MutationObserver === 'function' && document.body) {
            new MutationObserver(function (mutations) {
                mutations.forEach(function (m) {
                    each(m.addedNodes, function (node) { if (node.nodeType === 1) enhance(node); });
                });
            }).observe(document.body, { childList: true, subtree: true });
        }
        // Después del parse de unobtrusive (que corre en el ready de jQuery Validate).
        var $ = jq();
        if ($) $(function () { setTimeout(registerValidatorRules, 0); });
    }

    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start);
    else start();

    window.FieldFeedback = {
        setPasswordVisible: setPasswordVisible,
        validate: function (input) { if (!input) return; stateOf(input).touched = true; update(input, false); },
        enhance: enhance,
        _policy: function (value, policy) { return policyStatus(value, policy).filter(function (r) { return !r.ok; }).map(function (r) { return r.rule; }); },
        _missingMessage: missingMessage
    };
})();
