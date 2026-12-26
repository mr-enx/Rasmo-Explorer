import {makeDocx} from '../editor/word.js'
const content=[{type:'paragraph',content:[{type:'text',text:'سلام',marks:[{type:'bold'}]}]}]
console.log(await makeDocx('Test',{content}))
