// Assets are provided offline by the MIT-licensed BlazorMonaco NuGet package.
// No CDN, npm, or BlazorMonaco global interop wrapper is used.
const vs = new URL('_content/BlazorMonaco/lib/monaco-editor/min/vs', document.baseURI).href;
let loading;
async function loadMonaco() {
    if (globalThis.monaco?.editor) return globalThis.monaco;
    if (!loading) loading = new Promise((resolve, reject) => {
        const start = () => {
            const amd = globalThis.require;
            if (!amd?.config) { reject(new Error('Monaco AMD loader unavailable.')); return; }
            amd.config({ paths: { vs } });
            amd(['vs/editor/editor.main'], () => resolve(globalThis.monaco), reject);
        };
        if (globalThis.require?.config) start();
        else {
            const script = document.createElement('script');
            script.src = `${vs}/loader.js`;
            script.onload = start;
            script.onerror = () => {
                script.remove();
                reject(new Error('Offline Monaco assets missing: add BlazorMonaco 3.5.0 to ForgeApp.'));
            };
            document.head.appendChild(script);
        }
    }).then(monaco => {
        if (!monaco.languages.getLanguages().some(language => language.id === 'forge-matlab')) {
            monaco.languages.register({ id: 'forge-matlab', extensions: ['.m'] });
            monaco.languages.setMonarchTokensProvider('forge-matlab', {
                keywords: ['function', 'end', 'if', 'else', 'elseif', 'for', 'while', 'return', 'break', 'continue', 'switch', 'case', 'otherwise', 'try', 'catch'],
                tokenizer: { root: [
                    [/%.*$/, 'comment'],
                    [/"(?:[^"\\]|\\.)*"/, 'string'],
                    [/'(?:[^']|'')*'/, 'string'],
                    [/\b\d+(?:\.\d+)?(?:[eE][+-]?\d+)?\b/, 'number'],
                    [/[a-zA-Z_]\w*/, { cases: { '@keywords': 'keyword', '@default': 'identifier' } }],
                    [/[+\-*\/=<>~&|^:]+/, 'operator']
                ] }
            });
            monaco.languages.setLanguageConfiguration('forge-matlab', {
                comments: { lineComment: '%' }, brackets: [['(', ')'], ['[', ']'], ['{', '}']]
            });
        }
        return monaco;
    }).catch(error => { loading = null; throw error; });
    return loading;
}

export class Editor {
    constructor(element, dotNetRef, monaco) {
        this.monaco = monaco;
        this.dotNetRef = dotNetRef;
        this.model = monaco.editor.createModel('', 'plaintext');
        this.editor = monaco.editor.create(element, {
            model: this.model, theme: 'vs-dark', automaticLayout: true,
            minimap: { enabled: false }, readOnly: true, fontSize: 14
        });
        this.change = this.editor.onDidChangeModelContent(() => {
            if (!this.setting && !this.disposed) this.dotNetRef.invokeMethodAsync('EditorChanged').catch(() => {});
        });
    }
    setFile(path, content) {
        const extension = path.split('.').pop().toLowerCase();
        const language = { m: 'forge-matlab', json: 'json', svg: 'xml', md: 'markdown' }[extension] || 'plaintext';
        this.setting = true;
        try {
            this.monaco.editor.setModelLanguage(this.model, language);
            this.model.setValue(content);
            this.monaco.editor.setModelMarkers(this.model, 'forge-validation', []);
            this.editor.updateOptions({ readOnly: false });
        } finally { this.setting = false; }
    }
    getValue() { return this.model.getValue(); }
    setReadOnly(value) { this.editor.updateOptions({ readOnly: value }); }
    showErrors(errors) {
        this.monaco.editor.setModelMarkers(this.model, 'forge-validation', errors.map(error => ({
            severity: this.monaco.MarkerSeverity.Error,
            message: error.message,
            startLineNumber: error.line || 1, endLineNumber: error.line || 1,
            startColumn: error.column || 1, endColumn: (error.column || 1) + 1
        })));
    }
    dispose() {
        this.disposed = true;
        this.change.dispose();
        this.editor.dispose();
        this.model.dispose();
        this.dotNetRef = null;
    }
}
export async function create(element, dotNetRef) {
    return new Editor(element, dotNetRef, await loadMonaco());
}
